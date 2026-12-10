using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TeacherHelper.Shared;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Teacher;

/// <summary>
/// Shares the teacher's screen: FFmpeg captures and compresses it ONCE (H.264 in MPEG-TS), then the same bytes go
/// to every student — as one UDP multicast stream for the whole class, plus a TCP copy for each PC that cannot
/// receive the multicast. The cost on the teacher PC does not grow with the number of students.
/// </summary>
sealed class ScreenCaster
{
    /// <summary>7 MPEG-TS packets: the classic size that fits one Ethernet / Wi-Fi frame.</summary>
    const int ChunkSize = 7 * 188;

    readonly object _gate = new();
    readonly List<RelayClient> _clients = new();
    readonly List<UdpClient> _multicast = new();
    TcpListener? _listener;
    Process? _ffmpeg;
    IPEndPoint _group = new(IPAddress.Parse(Defaults.MulticastGroup), Ports.Multicast);
    string _token = "";
    /// <summary>Per-PC relay queue, in chunks: ~<see cref="QueueSeconds"/> of the current stream.</summary>
    int _queueChunks = QueueChunksFor(1500);
    /// <summary>Relay mode: the video comes from <see cref="Push"/> (a student's screen), not from the teacher's FFmpeg.</summary>
    volatile bool _external;
    readonly object _pushGate = new();
    readonly byte[] _carry = new byte[ChunkSize];
    int _carried;
    object? _pushSource;

    public static string? FfmpegPath
    {
        get
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>Secret the students present to the relay; new for each share.</summary>
    public string Token => _token;

    public bool IsRunning => _ffmpeg is not null || _external;

    /// <summary>FFmpeg stopped on its own (worker thread). Argument: last error line.</summary>
    public event Action<string>? Crashed;

    /// <param name="drawMouse">false: the pointer is sent apart (<see cref="CursorCaster"/>), not drawn into the video.</param>
    public void Start(StreamPreset preset, bool multicast, string encoder, string capture, bool drawMouse)
    {
        Stop();
        _token = Crypto.NewNonce();
        _queueChunks = QueueChunksFor(preset.BitrateKbps);
        EnsureRelayListener();
        if (multicast) OpenMulticastSockets();

        var args = BuildArguments(preset, encoder, capture, drawMouse);
        Log.Info($"Starting ffmpeg: {args}");
        var psi = new ProcessStartInfo(FfmpegPath!, args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        var proc = Process.Start(psi)!;
        try { proc.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        _ffmpeg = proc;

        var lastError = new StringBuilder();
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            Log.Info("ffmpeg: " + e.Data);
            lock (lastError) lastError.Clear().Append(e.Data);
        };
        proc.BeginErrorReadLine();
        var thread = new Thread(() => Pump(proc, lastError)) { IsBackground = true, Name = "ScreenCaster" };
        thread.Start();
    }

    /// <summary>
    /// Relays a stream that is already compressed (a student's screen, see <see cref="StudentViewer.Tap"/>) to the
    /// students, exactly like the teacher's own screen: no FFmpeg runs here, so it costs the teacher PC nothing.
    /// </summary>
    public void StartRelay(bool multicast, int bitrateKbps)
    {
        Stop();
        _token = Crypto.NewNonce();
        _queueChunks = QueueChunksFor(bitrateKbps);
        EnsureRelayListener();
        if (multicast) OpenMulticastSockets();
        lock (_pushGate)
        {
            _carried = 0;
            _pushSource = null;
        }
        _external = true;
        Log.Info("Relaying a student's screen to the class");
    }

    /// <summary>MPEG-TS bytes in any sizes (relay mode); <paramref name="source"/>: a new one = a new stream, cut on its first byte.</summary>
    public void Push(object source, byte[] data, int count)
    {
        if (!_external) return;
        lock (_pushGate)
        {
            if (!ReferenceEquals(source, _pushSource))
            {
                _pushSource = source;
                _carried = 0;
            }
            int offset = 0;
            while (offset < count)
            {
                int n = Math.Min(ChunkSize - _carried, count - offset);
                Buffer.BlockCopy(data, offset, _carry, _carried, n);
                _carried += n;
                offset += n;
                if (_carried < ChunkSize) break;
                var chunk = new byte[ChunkSize];
                Buffer.BlockCopy(_carry, 0, chunk, 0, ChunkSize);
                _carried = 0;
                Distribute(chunk);
            }
        }
    }

    public void Stop()
    {
        _external = false;
        var proc = _ffmpeg;
        _ffmpeg = null;
        if (proc is not null)
        {
            try { if (!proc.HasExited) proc.Kill(); } catch { }
            proc.Dispose();
        }
        List<RelayClient> clients;
        lock (_gate)
        {
            foreach (var u in _multicast) u.Close();
            _multicast.Clear();
            clients = _clients.ToList(); // Close() removes the client from _clients
            _clients.Clear();
        }
        foreach (var c in clients) c.Close();
    }

    // ------------------------------------------------------------------ FFmpeg

    static string BuildArguments(StreamPreset p, string encoder, string capture, bool drawMouse)
    {
        var screen = Screen.PrimaryScreen.Bounds; // a projector in "extend" mode must not widen the picture
        // 5 s between full refreshes. A key frame every 2 s cost 1.5 Mbps on a still 1080p screen and, being
        // squeezed by the bitrate cap, made text pulse between sharp and blurry (docs/video-benchmark.md).
        int gop = p.Fps * 5;
        var hw = encoder != "libx264";
        int mouse = drawMouse ? 1 : 0;

        var input = capture == "ddagrab"
            // Desktop Duplication (Windows 8+): captured by the GPU, much lighter than GDI.
            ? $"-f lavfi -i ddagrab=output_idx=0:framerate={p.Fps}:draw_mouse={mouse},hwdownload,format=bgra"
            : $"-f gdigrab -framerate {p.Fps} -draw_mouse {mouse} -offset_x {screen.X} -offset_y {screen.Y} " +
              $"-video_size {screen.Width}x{screen.Height} -i desktop";

        // Native size when the screen fits the preset (sharpest text); otherwise scale down, keeping the aspect
        // ratio with an even width. Never upscale.
        var format = $"format={(hw ? "nv12" : "yuv420p")}";
        var filter = screen.Height <= p.Height
            ? $"-vf crop=trunc(iw/2)*2:trunc(ih/2)*2,{format}" // 4:2:0 needs even sizes
            : $"-vf scale=-2:{p.Height / 2 * 2}:flags=bicubic,{format}";

        // Extra key frames at 0, 0.5 and 1 s, then every 2 s until 10 s, so every student starts at once: a slow PC
        // that joins the multicast a moment late waits 0.5 s instead of a whole GOP, and those that fall back to
        // the TCP relay after 3 s are covered too. Hardware encoders must be told to make them real IDR frames.
        const string startKeys = "-force_key_frames expr:lt(t,10)*gte(t,if(lt(n_forced,3),0.5*n_forced,2*(n_forced-2)))";
        // The preset is what goes on the network: MPEG-TS + TCP/IP add ~10 % (1.5 Mbps of video measured 1.65 Mbps
        // on the wire), so the video gets 90 % of it. A half-second VBV: a 1 s one let each scroll burst a whole
        // extra second of data onto a link that has no spare room, which then queued up as delay.
        int kbps = p.BitrateKbps * 9 / 10;
        int vbv = kbps / 2;
        var rate = $"-b:v {kbps}k -maxrate {kbps}k -bufsize {vbv}k";
        var codec = encoder switch
        {
            "h264_qsv" => $"-c:v h264_qsv -preset veryfast -async_depth 1 -look_ahead 0 -bf 0 -g {gop} {startKeys} -forced_idr 1 {rate}",
            "h264_amf" => $"-c:v h264_amf -usage lowlatency -rc cbr -bf 0 -g {gop} {startKeys} -forced_idr 1 {rate}",
            "h264_nvenc" => $"-c:v h264_nvenc -preset p1 -tune ll -zerolatency 1 -rc cbr -bf 0 -g {gop} {startKeys} -forced-idr 1 {rate}",
            // Software: constant quality capped at the preset bitrate, so a still screen (Word, Excel) costs
            // little on the network while moving content never exceeds the cap. Periodic intra refresh instead of
            // key frames: a column of fresh blocks sweeps the picture every 5 s, so a PC that lost packets or joined
            // late heals without the bitrate spikes of a full key frame.
            // "superfast" (vs ultrafast): ~30 % less data on still text, recovers much faster after scrolling,
            // ~25 % of one i3 core at 1080p15.
            _ => $"-c:v libx264 -preset superfast -tune zerolatency -sc_threshold 0 -g {gop} -intra-refresh 1 {startKeys} " +
                 $"-crf 23 -maxrate {kbps}k -bufsize {vbv}k",
        };

        return $"-hide_banner -loglevel error {input} {filter} {codec} -an " +
               "-f mpegts -muxdelay 0 -muxpreload 0 -flush_packets 1 pipe:1";
    }

    void Pump(Process proc, StringBuilder lastError)
    {
        var buffer = new byte[ChunkSize * 16];
        int filled = 0;
        try
        {
            var output = proc.StandardOutput.BaseStream;
            int n;
            while ((n = output.Read(buffer, filled, buffer.Length - filled)) > 0)
            {
                filled += n;
                int offset = 0;
                for (; filled - offset >= ChunkSize; offset += ChunkSize)
                {
                    var chunk = new byte[ChunkSize];
                    Buffer.BlockCopy(buffer, offset, chunk, 0, ChunkSize);
                    Distribute(chunk);
                }
                Buffer.BlockCopy(buffer, offset, buffer, 0, filled - offset);
                filled -= offset;
            }
        }
        catch (Exception ex)
        {
            Log.Info($"ffmpeg output ended: {ex.Message}");
        }

        if (ReferenceEquals(proc, _ffmpeg))
        {
            string error;
            lock (lastError) error = lastError.ToString();
            Log.Error($"ffmpeg stopped unexpectedly: {error}");
            Crashed?.Invoke(error);
        }
    }

    void Distribute(byte[] chunk)
    {
        lock (_gate)
        {
            foreach (var udp in _multicast)
            {
                try { udp.Send(chunk, chunk.Length, _group); }
                catch { /* interface went down */ }
            }
            foreach (var client in _clients) client.Enqueue(chunk);
        }
    }

    /// <summary>
    /// One sender per network card, with TTL 1 (never leaves the classroom network). The default route is not
    /// always the classroom card (VirtualBox, VPN, second Wi-Fi...), so each card gets its own copy.
    /// </summary>
    void OpenMulticastSockets()
    {
        _group = new IPEndPoint(IPAddress.Parse(Defaults.MulticastGroup), Ports.Multicast);
        lock (_gate)
        {
            foreach (var address in NetUtil.LocalAddresses())
            {
                try
                {
                    var udp = new UdpClient(new IPEndPoint(address.Address, 0));
                    udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                    udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
                        address.Address.GetAddressBytes());
                    udp.Client.SendBufferSize = 512 * 1024;
                    _multicast.Add(udp);
                }
                catch (Exception ex)
                {
                    Log.Error($"Multicast sender on {address.Address} failed", ex);
                }
            }
        }
    }

    // ------------------------------------------------------------------ TCP relay

    void EnsureRelayListener()
    {
        if (_listener is not null) return;
        _listener = NetUtil.Listen(Ports.Relay);
        _ = Task.Run(AcceptLoopAsync);
    }

    async Task AcceptLoopAsync()
    {
        while (true)
        {
            try
            {
                var tcp = await _listener!.AcceptTcpClientAsync().ConfigureAwait(false);
                _ = Task.Run(() => AdmitAsync(tcp));
            }
            catch (Exception ex)
            {
                Log.Error("Relay accept failed", ex);
                await Task.Delay(1000).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The student first sends the share token and a newline.</summary>
    async Task AdmitAsync(TcpClient tcp)
    {
        try
        {
            tcp.NoDelay = true;
            // Small: a PC whose link cannot keep up must fill its queue (and lose the backlog) quickly, not hide
            // seconds of video in the socket. 256 KB here was ~1.4 s of delay at 1.5 Mbps.
            tcp.SendBufferSize = 32 * 1024;
            var stream = tcp.GetStream();
            var line = new StringBuilder();
            var one = new byte[1];
            while (line.Length < 64)
            {
                var read = stream.ReadAsync(one, 0, 1);
                if (await Task.WhenAny(read, Task.Delay(5000)).ConfigureAwait(false) != read || await read == 0)
                    throw new IOException("No token");
                if (one[0] == (byte)'\n') break;
                line.Append((char)one[0]);
            }
            if (!IsRunning || !Crypto.SameText(line.ToString(), _token))
                throw new IOException("Wrong token");

            var client = new RelayClient(tcp, _queueChunks);
            lock (_gate) _clients.Add(client);
            client.Closed += () => { lock (_gate) _clients.Remove(client); };
            Log.Info($"Relay client {tcp.Client.RemoteEndPoint} admitted");
        }
        catch (Exception ex)
        {
            Log.Info($"Relay client rejected: {ex.Message}");
            tcp.Close();
        }
    }

    const double QueueSeconds = 0.4;

    static int QueueChunksFor(int bitrateKbps) =>
        Math.Max(24, (int)(bitrateKbps * 1000 / 8.0 * QueueSeconds / ChunkSize));

    /// <summary>
    /// A student fed over TCP. The queue holds ~0.4 s of video (it used to hold 2–3 s, which on a link only just as
    /// fast as the stream became 2–3 s of lasting delay); when a slow PC falls further behind, its queue is emptied
    /// (the picture freezes briefly and heals within one refresh period) so it never slows down the others.
    /// </summary>
    sealed class RelayClient
    {
        readonly TcpClient _tcp;
        readonly BlockingCollection<byte[]> _queue;
        int _closed;

        public RelayClient(TcpClient tcp, int maxQueued)
        {
            _tcp = tcp;
            _queue = new(new ConcurrentQueue<byte[]>(), maxQueued);
            new Thread(SendLoop) { IsBackground = true, Name = "Relay" }.Start();
        }

        public event Action? Closed;

        public void Enqueue(byte[] chunk)
        {
            if (_queue.TryAdd(chunk)) return;
            while (_queue.TryTake(out _)) { }
            _queue.TryAdd(chunk);
        }

        void SendLoop()
        {
            try
            {
                var stream = _tcp.GetStream();
                foreach (var chunk in _queue.GetConsumingEnumerable())
                    stream.Write(chunk, 0, chunk.Length);
            }
            catch (Exception ex)
            {
                Log.Info($"Relay client left: {ex.Message}");
            }
            Close();
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1) return;
            _queue.CompleteAdding();
            try { _tcp.Close(); } catch { }
            Closed?.Invoke();
        }
    }

    // ------------------------------------------------------------------ hardware detection

    /// <summary>
    /// Finds, once, the lightest encoder and capture method that work on this PC:
    /// Intel Quick Sync, AMD, NVIDIA, else software x264; Desktop Duplication (8+), else GDI (7).
    /// </summary>
    public static CasterHardware Detect()
    {
        string encoder = "libx264";
        foreach (var candidate in new[] { "h264_qsv", "h264_amf", "h264_nvenc" })
        {
            if (Probe($"-f lavfi -i color=c=black:s=640x360:r=10 -frames:v 5 -vf format=nv12 -c:v {candidate} -f null -"))
            {
                encoder = candidate;
                break;
            }
        }

        var capture = Environment.OSVersion.Version >= new Version(6, 2)
                      && Probe("-f lavfi -i ddagrab=framerate=5,hwdownload,format=bgra -frames:v 2 -f null -")
            ? "ddagrab"
            : "gdigrab";

        Log.Info($"Screen sharing will use encoder={encoder}, capture={capture}");
        return new CasterHardware(encoder, capture);
    }

    static bool Probe(string args)
    {
        try
        {
            var psi = new ProcessStartInfo(FfmpegPath!, "-hide_banner -loglevel error " + args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            _ = p.StandardError.ReadToEndAsync(); // drain so ffmpeg never blocks on a full pipe
            if (!p.WaitForExit(15000))
            {
                p.Kill();
                return false;
            }
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>Encoder and capture method chosen for this PC (see <see cref="ScreenCaster.Detect"/>).</summary>
sealed class CasterHardware
{
    public CasterHardware(string encoder, string capture)
    {
        Encoder = encoder;
        Capture = capture;
    }

    public string Encoder { get; }
    public string Capture { get; }
}
