using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>One PC's TCP test (null = not measured).</summary>
sealed class TcpTestResult
{
    public double? PingMs, DownMbps, UpMbps;
    public string? Error;
}

/// <summary>
/// Teacher side of the network test page.
/// Test 1: one multicast stream, sent faster than any classroom Wi-Fi carries it; every PC reports what reached it,
/// which is the most the class-wide screen share can use. Test 2: one PC at a time over TCP (so the PCs do not share
/// the Wi-Fi during their turn): response time, then teacher → PC (download), then PC → teacher (upload, what
/// watching that PC needs).
/// </summary>
sealed class NetworkTester : IDisposable
{
    public const int Seconds = 3;

    /// <summary>Above what Wi-Fi multicast carries (APs send it at a low basic rate), low enough for a 100 Mbit cable.</summary>
    public const int MulticastKbps = 40_000;

    readonly TeacherController _ctl;
    readonly Dictionary<StudentItem, TaskCompletionSource<NetTestResultPayload>> _waiting = new();
    readonly ConcurrentDictionary<string, TaskCompletionSource<TcpClient>> _connections = new();
    TcpListener? _listener;
    string _testId = "";

    public NetworkTester(TeacherController ctl)
    {
        _ctl = ctl;
        _ctl.NetTestResultReceived += OnResult;
    }

    /// <summary>Datagrams sent by the last multicast test (each PC's share of them is its "received %").</summary>
    public long MulticastSent { get; private set; }

    public void Dispose()
    {
        _ctl.NetTestResultReceived -= OnResult;
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    void OnResult(StudentItem item, NetTestResultPayload result)
    {
        if (result.Id == _testId && _waiting.TryGetValue(item, out var tcs)) tcs.TrySetResult(result);
    }

    void Begin(string id, IEnumerable<StudentItem> pcs)
    {
        _testId = id;
        _waiting.Clear();
        foreach (var pc in pcs) _waiting[pc] = new TaskCompletionSource<NetTestResultPayload>();
    }

    // ---------------------------------------------------------------- test 1: multicast

    /// <summary>Every PC at once. Value null: the PC did not answer (old version, or the result was lost).</summary>
    public async Task<Dictionary<StudentItem, NetTestResultPayload?>> MulticastAsync(IList<StudentItem> pcs, CancellationToken ct)
    {
        var id = Crypto.NewNonce();
        Begin(id, pcs);
        var test = new NetTestPayload
        {
            Id = id, Mode = NetTestMode.Multicast, Port = Ports.NetTestMulticast, Group = Defaults.MulticastGroup, Seconds = Seconds,
        };
        foreach (var pc in pcs) await _ctl.SendNetTest(pc, test);
        await Task.Delay(1500, ct); // time to join the group
        MulticastSent = await Task.Run(() => SendMulticast(id, ct));
        ct.ThrowIfCancellationRequested();

        var all = Task.WhenAll(_waiting.Values.Select(t => t.Task));
        await Task.WhenAny(all, Task.Delay(6000, ct));
        ct.ThrowIfCancellationRequested();
        return _waiting.ToDictionary(p => p.Key, p => p.Value.Task.IsCompleted ? p.Value.Task.Result : null);
    }

    static long SendMulticast(string id, CancellationToken ct)
    {
        var sockets = new List<UdpClient>();
        foreach (var address in NetUtil.LocalAddresses())
        {
            try
            {
                var udp = new UdpClient(new IPEndPoint(address.Address, 0));
                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.Address.GetAddressBytes());
                udp.Client.SendBufferSize = 1024 * 1024;
                sockets.Add(udp);
            }
            catch (Exception ex)
            {
                Log.Info($"Network test: no multicast on {address.Address}: {ex.Message}");
            }
        }

        var target = new IPEndPoint(IPAddress.Parse(Defaults.MulticastGroup), Ports.NetTestMulticast);
        var packet = new byte[NetTestPacket.Size];
        Buffer.BlockCopy(NetTestPacket.Magic, 0, packet, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(NetTestPacket.IdHash(id)), 0, packet, 4, 4);
        double bytesPerMs = MulticastKbps / 8.0;
        long seq = 0;
        var clock = Stopwatch.StartNew();
        try
        {
            while (clock.ElapsedMilliseconds < Seconds * 1000 && !ct.IsCancellationRequested)
            {
                if (seq * NetTestPacket.Size > clock.Elapsed.TotalMilliseconds * bytesPerMs)
                {
                    Thread.Sleep(1);
                    continue;
                }
                Buffer.BlockCopy(BitConverter.GetBytes(seq), 0, packet, 8, 8);
                foreach (var udp in sockets)
                {
                    try { udp.Send(packet, packet.Length, target); } catch { }
                }
                seq++;
            }

            // End marker, several times: the PCs stop listening at once instead of waiting for their time limit.
            Buffer.BlockCopy(BitConverter.GetBytes(-1L), 0, packet, 8, 8);
            for (int i = 0; i < 10; i++)
            {
                foreach (var udp in sockets)
                {
                    try { udp.Send(packet, NetTestPacket.HeaderSize, target); } catch { }
                }
                Thread.Sleep(50);
            }
        }
        finally
        {
            foreach (var udp in sockets) udp.Close();
        }
        Log.Info($"Network test: {seq} multicast datagrams sent in {clock.ElapsedMilliseconds} ms on {sockets.Count} card(s)");
        return seq;
    }

    // ---------------------------------------------------------------- test 2: one PC over TCP

    public async Task<TcpTestResult> TcpAsync(StudentItem pc, CancellationToken ct)
    {
        var r = new TcpTestResult();
        if (pc.Session is not { } session)
        {
            r.Error = "غير متصل";
            return r;
        }
        try
        {
            EnsureListener();
        }
        catch (Exception ex)
        {
            r.Error = "تعذر فتح منفذ الاختبار: " + ex.Message;
            return r;
        }

        var id = Crypto.NewNonce();
        var token = Crypto.NewNonce();
        var connection = new TaskCompletionSource<TcpClient>();
        _connections[token] = connection;
        Begin(id, new[] { pc });
        var answer = _waiting[pc].Task;
        try
        {
            bool sent = await _ctl.SendNetTest(pc, new NetTestPayload
            {
                Id = id, Mode = NetTestMode.Tcp, Host = session.LocalIp.ToString(), Port = Ports.NetTest, Token = token, Seconds = Seconds,
            });
            if (!sent)
            {
                r.Error = "غير متصل";
                return r;
            }

            // The PC either connects, or answers at once with why it could not.
            var first = await Task.WhenAny(connection.Task, answer, Task.Delay(8000, ct));
            ct.ThrowIfCancellationRequested();
            if (first != connection.Task)
            {
                r.Error = first == answer ? answer.Result.Error ?? "فشل الاختبار" : "لا يجيب (برنامج التلميذ قديم؟)";
                return r;
            }

            using var tcp = connection.Task.Result;
            using (ct.Register(() => tcp.Close()))
            {
                try
                {
                    await Task.Run(() => Measure(tcp, r));
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    r.Error = "انقطع الاتصال أثناء الاختبار";
                    Log.Info($"Network test with {pc.PcName} failed: {ex.Message}");
                }
            }
            ct.ThrowIfCancellationRequested();

            if (await Task.WhenAny(answer, Task.Delay(6000, ct)) == answer)
            {
                var a = answer.Result;
                if (a.Ok && a.Millis > 0) r.DownMbps = a.Bytes * 8.0 / a.Millis / 1000;
                else r.Error ??= a.Error;
            }
            else
            {
                r.Error ??= "لم تصل نتيجة التنزيل";
            }
            return r;
        }
        finally
        {
            _connections.TryRemove(token, out _);
        }
    }

    static void Measure(TcpClient tcp, TcpTestResult r)
    {
        tcp.NoDelay = true;
        tcp.SendBufferSize = 256 * 1024;
        tcp.ReceiveBufferSize = 256 * 1024;
        tcp.SendTimeout = 15000;
        tcp.ReceiveTimeout = 15000;
        var stream = tcp.GetStream();

        var times = new List<double>();
        var clock = new Stopwatch();
        for (int i = 0; i < 7; i++)
        {
            clock.Restart();
            stream.WriteByte((byte)'P');
            if (stream.ReadByte() != 'P') throw new InvalidDataException("bad echo");
            times.Add(clock.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        r.PingMs = times[times.Count / 2];

        stream.WriteByte((byte)'D');
        var buffer = new byte[64 * 1024];
        clock.Restart();
        while (clock.Elapsed.TotalSeconds < Seconds) stream.Write(buffer, 0, buffer.Length);
        tcp.Client.Shutdown(SocketShutdown.Send);

        long bytes = 0;
        var up = new Stopwatch();
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (!up.IsRunning) up.Start();
            bytes += n;
        }
        if (up.ElapsedMilliseconds > 0) r.UpMbps = bytes * 8.0 / up.ElapsedMilliseconds / 1000;
    }

    void EnsureListener()
    {
        if (_listener is not null) return;
        var listener = new TcpListener(IPAddress.Any, Ports.NetTest);
        listener.Start();
        _listener = listener;
        _ = Task.Run(() => AcceptLoopAsync(listener));
    }

    async Task AcceptLoopAsync(TcpListener listener)
    {
        while (true)
        {
            TcpClient tcp;
            try
            {
                tcp = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return; // window closed
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(listener, _listener)) return;
                Log.Error("Network test accept failed", ex);
                await Task.Delay(1000).ConfigureAwait(false);
                continue;
            }
            _ = Task.Run(() => AdmitAsync(tcp));
        }
    }

    async Task AdmitAsync(TcpClient tcp)
    {
        try
        {
            var read = ReadLineAsync(tcp.GetStream());
            if (await Task.WhenAny(read, Task.Delay(5000)).ConfigureAwait(false) != read) throw new TimeoutException("no token");
            var token = await read.ConfigureAwait(false);
            if (_connections.TryGetValue(token, out var waiting) && waiting.TrySetResult(tcp)) return;
            throw new InvalidDataException("unknown token");
        }
        catch (Exception ex)
        {
            Log.Info($"Network test connection rejected: {ex.Message}");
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
}
