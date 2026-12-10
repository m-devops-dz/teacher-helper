using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Receives the teacher's screen stream and hands it to the <see cref="ViewerController"/>.
/// First tries the class-wide multicast (one copy on the network for everybody); when nothing arrives
/// within a few seconds (router or Wi-Fi drops multicast) it switches to a personal TCP copy from the teacher.
/// </summary>
sealed class StreamReceiver
{
    static readonly TimeSpan FirstDataTimeout = TimeSpan.FromSeconds(3);
    static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(5);
    static readonly TimeSpan RelayStallTimeout = TimeSpan.FromSeconds(10);

    readonly ViewerController _viewer;
    readonly Dispatcher _ui;
    CancellationTokenSource? _cts;
    string? _transport;

    public StreamReceiver(ViewerController viewer, Dispatcher ui)
    {
        _viewer = viewer;
        _ui = ui;
    }

    /// <summary><see cref="Shared.Transport"/> value, or null when not receiving.</summary>
    public string? Transport => _transport;

    /// <summary>Raised on the UI thread when <see cref="Transport"/> changes.</summary>
    public event Action? TransportChanged;

    public void Start(SharePayload share, IPAddress teacher)
    {
        Stop();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = Task.Run(() => RunAsync(share, teacher, cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        SetTransport(null);
    }

    async Task RunAsync(SharePayload share, IPAddress teacher, CancellationToken ct)
    {
        try
        {
            if (!share.ForceUnicast && await ReceiveMulticastAsync(share, ct)) return;
            await ReceiveRelayAsync(share, teacher, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Error("Stream receiver stopped", ex);
        }
        catch
        {
            // Cancelled: sockets were closed on purpose.
        }
    }

    /// <summary>Returns false when multicast does not work here (the caller then falls back to the relay).</summary>
    async Task<bool> ReceiveMulticastAsync(SharePayload share, CancellationToken ct)
    {
        var group = IPAddress.Parse(share.MulticastGroup);
        using var udp = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = false };
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        // Room for a burst while ffplay is busy, not for seconds of backlog (1 MB was ~5 s at 1.5 Mbps).
        udp.Client.ReceiveBufferSize = 256 * 1024;
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, share.MulticastPort));

        // Join on every network card: the default one is not always the classroom network.
        int joined = 0;
        foreach (var address in NetUtil.LocalAddresses())
        {
            try
            {
                udp.JoinMulticastGroup(group, address.Address);
                joined++;
            }
            catch (SocketException ex)
            {
                Log.Info($"Multicast join on {address.Address} failed: {ex.Message}");
            }
        }
        if (joined == 0) udp.JoinMulticastGroup(group);

        using var reg = ct.Register(() => udp.Close());
        bool receiving = false;
        while (!ct.IsCancellationRequested)
        {
            var receive = udp.ReceiveAsync();
            var limit = receiving ? StallTimeout : FirstDataTimeout;
            if (await Task.WhenAny(receive, Task.Delay(limit, ct)).ConfigureAwait(false) != receive)
            {
                if (ct.IsCancellationRequested) return true;
                Log.Info(receiving ? "Multicast stream stalled; switching to unicast" : "No multicast data; using unicast");
                return false;
            }
            var packet = await receive.ConfigureAwait(false);
            if (!receiving)
            {
                receiving = true;
                Log.Info("Receiving the teacher's screen by multicast");
                SetTransport(Shared.Transport.Multicast);
            }
            _viewer.Write(packet.Buffer, 0, packet.Buffer.Length);
        }
        return true;
    }

    async Task ReceiveRelayAsync(SharePayload share, IPAddress teacher, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, ReceiveBufferSize = 64 * 1024 };
                using var reg = ct.Register(() => tcp.Close());
                await NetUtil.ConnectAsync(tcp, teacher, share.RelayPort, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                var stream = tcp.GetStream();
                var hello = Encoding.ASCII.GetBytes(share.Token + "\n");
                await stream.WriteAsync(hello, 0, hello.Length).ConfigureAwait(false);

                Log.Info("Receiving the teacher's screen by unicast");
                SetTransport(Shared.Transport.Unicast);
                while (true)
                {
                    var read = stream.ReadAsync(buffer, 0, buffer.Length);
                    if (await Task.WhenAny(read, Task.Delay(RelayStallTimeout, ct)).ConfigureAwait(false) != read)
                        throw new TimeoutException("Relay stalled");
                    int n = await read.ConfigureAwait(false);
                    if (n == 0) throw new EndOfStreamException("Relay closed");
                    _viewer.Write(buffer, 0, n);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Log.Info($"Relay connection ended: {ex.Message}");
            }
            try { await Task.Delay(2000, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    void SetTransport(string? value)
    {
        if (_transport == value) return;
        _transport = value;
        _ui.BeginInvoke(new Action(() => TransportChanged?.Invoke()));
    }
}
