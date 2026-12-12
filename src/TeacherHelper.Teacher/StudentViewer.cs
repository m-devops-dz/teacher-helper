using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Receives one student's screen (H.264 in MPEG-TS over TCP <see cref="Ports.View"/>, sent by the student's FFmpeg)
/// and decodes it with the teacher's FFmpeg into raw BGRA frames shown in a <see cref="WriteableBitmap"/>.
/// Only the newest frame is kept: a busy teacher PC skips frames instead of falling behind.
/// </summary>
sealed class StudentViewer
{
    readonly Dispatcher _ui;
    readonly object _gate = new();
    TcpListener? _listener;
    string _token = "";
    int _width, _height;
    Process? _ffmpeg;
    TcpClient? _tcp;
    byte[]? _pending, _spare;
    bool _renderQueued;

    public StudentViewer(Dispatcher ui) => _ui = ui;

    public WriteableBitmap? Bitmap { get; private set; }

    /// <summary>Pictures shown since <see cref="Start"/> (diagnostics).</summary>
    public int FramesShown { get; private set; }

    /// <summary>
    /// Every byte of the student's stream as it arrives (worker thread; arguments: the connection, buffer, count):
    /// lets the teacher show this screen to the class without compressing it again.
    /// </summary>
    public Action<object, byte[], int>? Tap { get; set; }

    /// <summary>First picture arrived (UI thread).</summary>
    public event Action? FirstFrame;

    /// <summary>The stream stopped (UI thread). Argument: why, or null when stopped on purpose.</summary>
    public event Action<string?>? Ended;

    /// <summary>Waits for the student; returns the token it must present. Picture size: the student's screen, at most 1920×1080.</summary>
    public string Start(int screenWidth, int screenHeight)
    {
        Stop();
        EnsureListener();
        if (screenWidth <= 0 || screenHeight <= 0)
        {
            screenWidth = 1280;
            screenHeight = 720;
        }
        double scale = Math.Min(1, Math.Min(1920.0 / screenWidth, 1080.0 / screenHeight));
        _width = Math.Max(2, (int)(screenWidth * scale) / 2 * 2);
        _height = Math.Max(2, (int)(screenHeight * scale) / 2 * 2);
        Bitmap = new WriteableBitmap(_width, _height, 96, 96, PixelFormats.Bgr32, null);
        FramesShown = 0;
        _token = Crypto.NewNonce();
        return _token;
    }

    public void Stop()
    {
        Process? proc;
        TcpClient? tcp;
        lock (_gate)
        {
            _token = "";
            proc = _ffmpeg;
            tcp = _tcp;
            _ffmpeg = null;
            _tcp = null;
            _pending = null;
        }
        if (proc is not null)
        {
            try { if (!proc.HasExited) proc.Kill(); } catch { }
            proc.Dispose();
        }
        try { tcp?.Close(); } catch { }
    }

    void EnsureListener()
    {
        if (_listener is not null) return;
        _listener = NetUtil.Listen(Ports.View);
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
                Log.Error("Viewer accept failed", ex);
                await Task.Delay(1000).ConfigureAwait(false);
            }
        }
    }

    async Task AdmitAsync(TcpClient tcp)
    {
        try
        {
            tcp.NoDelay = true;
            tcp.ReceiveBufferSize = 256 * 1024;
            var stream = tcp.GetStream();
            var read = ReadLineAsync(stream);
            if (await Task.WhenAny(read, Task.Delay(5000)).ConfigureAwait(false) != read) throw new TimeoutException("no token");
            var token = await read.ConfigureAwait(false);

            Process proc;
            lock (_gate)
            {
                if (_token.Length == 0 || !Crypto.SameText(token, _token)) throw new InvalidDataException("wrong token");
                _token = ""; // one connection per watch
                proc = StartDecoder();
                _ffmpeg = proc;
                _tcp = tcp;
            }
            Log.Info($"Watching {tcp.Client.RemoteEndPoint}");
            int frameSize = _width * _height * 4;
            new Thread(() => Feed(proc, stream)) { IsBackground = true, Name = "ViewerIn" }.Start();
            new Thread(() => ReadFrames(proc, frameSize)) { IsBackground = true, Name = "ViewerOut" }.Start();
        }
        catch (Exception ex)
        {
            Log.Info($"Viewer connection rejected: {ex.Message}");
            tcp.Close();
        }
    }

    static async Task<string> ReadLineAsync(NetworkStream stream)
    {
        var sb = new StringBuilder();
        var one = new byte[1];
        while (sb.Length < 200 && await stream.ReadAsync(one, 0, 1).ConfigureAwait(false) == 1)
        {
            if (one[0] == '\n') return sb.ToString().Trim();
            sb.Append((char)one[0]);
        }
        throw new InvalidDataException("bad token line");
    }

    Process StartDecoder()
    {
        // No "-fflags nobuffer": it throws away the packets read while probing, i.e. the first key frame
        // (docs/video-benchmark.md). full_chroma_int: colour edges of text stay crisp when converting to BGRA.
        var args = "-hide_banner -loglevel error -flags low_delay -probesize 32 -analyzeduration 0 " +
                   $"-f mpegts -i pipe:0 -an -vf scale={_width}:{_height}:flags=bicubic+full_chroma_int+accurate_rnd,format=bgra " +
                   "-fps_mode passthrough -f rawvideo pipe:1";
        var proc = Process.Start(new ProcessStartInfo(ScreenCaster.FfmpegPath!, args)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        })!;
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info("ffmpeg (viewer): " + e.Data);
        };
        proc.BeginErrorReadLine();
        return proc;
    }

    /// <summary>Socket to FFmpeg's input.</summary>
    void Feed(Process proc, NetworkStream stream)
    {
        try
        {
            var input = proc.StandardInput.BaseStream;
            var buffer = new byte[64 * 1024];
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                Tap?.Invoke(stream, buffer, n);
                input.Write(buffer, 0, n);
                input.Flush();
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Viewer input ended: {ex.Message}");
        }
        try { proc.StandardInput.Close(); } catch { }
    }

    /// <summary>FFmpeg's output (fixed-size BGRA frames) to the bitmap.</summary>
    void ReadFrames(Process proc, int frameSize)
    {
        bool first = true;
        try
        {
            var output = proc.StandardOutput.BaseStream;
            while (true)
            {
                var frame = TakeSpare(frameSize);
                int filled = 0;
                while (filled < frameSize)
                {
                    int n = output.Read(frame, filled, frameSize - filled);
                    if (n <= 0) throw new EndOfStreamException();
                    filled += n;
                }
                bool queue;
                lock (_gate)
                {
                    if (!ReferenceEquals(proc, _ffmpeg)) return;
                    if (_pending is not null) _spare = _pending; // the UI did not take the last one: drop it
                    _pending = frame;
                    queue = !_renderQueued;
                    _renderQueued = true;
                }
                // Below input priority: on a weak teacher PC, drawing 1080p pictures must never delay the mouse and
                // keyboard events the teacher sends while controlling (frames are dropped instead).
                if (queue) _ui.BeginInvoke(DispatcherPriority.Background, new Action(Render));
                if (first)
                {
                    first = false;
                    _ui.BeginInvoke(new Action(() => FirstFrame?.Invoke()));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or ObjectDisposedException or InvalidOperationException)
        {
        }

        bool mine;
        lock (_gate) mine = ReferenceEquals(proc, _ffmpeg);
        if (!mine) return; // stopped on purpose
        Log.Info("Student screen stream ended");
        Stop();
        _ui.BeginInvoke(new Action(() => Ended?.Invoke(L.T("انقطع الاتصال بحاسوب التلميذ"))));
    }

    byte[] TakeSpare(int size)
    {
        lock (_gate)
        {
            var b = _spare;
            _spare = null;
            return b is not null && b.Length == size ? b : new byte[size];
        }
    }

    void Render()
    {
        byte[]? frame;
        lock (_gate)
        {
            _renderQueued = false;
            frame = _pending;
            _pending = null;
        }
        var bmp = Bitmap;
        if (frame is null || bmp is null || frame.Length != bmp.PixelWidth * bmp.PixelHeight * 4) return;
        bmp.WritePixels(new Int32Rect(0, 0, bmp.PixelWidth, bmp.PixelHeight), frame, bmp.PixelWidth * 4, 0);
        FramesShown++;
        lock (_gate) _spare ??= frame;
    }
}
