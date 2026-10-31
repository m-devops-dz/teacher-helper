using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Finds the teacher (UDP beacon or fixed host) and keeps a control connection open, reconnecting forever.
/// Events are raised on the UI dispatcher.
/// </summary>
sealed class TeacherLink
{
    static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(20);

    readonly byte[] _key;
    readonly string? _fixedHost;
    readonly Dispatcher _ui;
    volatile IPAddress? _discovered;
    volatile int _discoveredPort = Ports.Control;
    volatile SecureChannel? _channel;
    readonly object _sendGate = new();
    Task _sendTail = Task.FromResult(0);

    public TeacherLink(ClassFile cls, Dispatcher ui)
    {
        _key = Crypto.DeriveClassKey(cls.ClassPassword);
        _fixedHost = string.IsNullOrWhiteSpace(cls.TeacherHost) ? null : cls.TeacherHost!.Trim();
        _ui = ui;
    }

    public IPAddress? TeacherAddress { get; private set; }
    public string TeacherName { get; private set; } = "";
    public bool IsConnected => _channel is not null;

    /// <summary>Builds the hello payload on the UI thread; argument is the local IP used for the connection.</summary>
    public Func<string, string, HelloPayload>? BuildHello { get; set; }

    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<Envelope>? CommandReceived;

    public void Start()
    {
        if (_fixedHost is null) _ = Task.Run(DiscoveryLoopAsync);
        _ = Task.Run(ConnectLoopAsync);
    }

    /// <summary>Queued, in order (a quiz answer changed twice must arrive in the order it was given).</summary>
    public void Send(string type, object? payload = null)
    {
        var ch = _channel;
        if (ch is null) return;
        lock (_sendGate)
        {
            _sendTail = _sendTail.ContinueWith(async _ =>
            {
                try { await ch.SendAsync(type, payload).ConfigureAwait(false); }
                catch (Exception ex) { Log.Error($"Send {type} failed", ex); }
            }, TaskScheduler.Default).Unwrap();
        }
    }

    async Task DiscoveryLoopAsync()
    {
        while (true)
        {
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, Ports.Discovery));
                Log.Info($"Listening for teacher beacons on UDP {Ports.Discovery}");
                while (true)
                {
                    var r = await udp.ReceiveAsync();
                    if (Beacon.TryRead(r.Buffer, _key, out int port, out _))
                    {
                        _discovered = r.RemoteEndPoint.Address;
                        _discoveredPort = port;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Discovery listener failed", ex);
                await Task.Delay(3000);
            }
        }
    }

    async Task ConnectLoopAsync()
    {
        while (true)
        {
            int port = _fixedHost is null ? _discoveredPort : Ports.Control;
            var host = await ResolveTeacherAsync();
            if (host is null)
            {
                await Task.Delay(1000);
                continue;
            }

            try
            {
                await RunSessionAsync(host, port);
            }
            catch (Exception ex)
            {
                if (_channel is not null) Log.Info($"Connection to teacher {host} ended: {ex.Message}");
            }
            finally
            {
                if (_channel is not null)
                {
                    _channel = null;
                    _ = _ui.InvokeAsync(() => Disconnected?.Invoke());
                }
            }

            // Wait for a fresh beacon in case the teacher moved to another IP.
            if (_fixedHost is null) _discovered = null;
            await Task.Delay(2000);
        }
    }

    async Task<IPAddress?> ResolveTeacherAsync()
    {
        if (_fixedHost is null) return _discovered;
        if (IPAddress.TryParse(_fixedHost, out var ip)) return ip;
        try
        {
            var all = await Dns.GetHostAddressesAsync(_fixedHost);
            return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        }
        catch
        {
            return null;
        }
    }

    async Task RunSessionAsync(IPAddress host, int port)
    {
        using var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        await NetUtil.ConnectAsync(tcp, host, port, TimeSpan.FromSeconds(5));

        var ch = new SecureChannel(tcp.GetStream(), _key, isTeacher: false);
        var challenge = await ch.ReceiveRawAsync(TimeSpan.FromSeconds(10));
        if (challenge.T != MsgType.Challenge) throw new InvalidDataException("Expected challenge");
        var cp = challenge.Data<ChallengePayload>();

        var studentNonce = Crypto.NewNonce();
        ch.EstablishSession(cp.Nonce, studentNonce);

        var localIp = ((IPEndPoint)tcp.Client.LocalEndPoint!).Address;
        var mac = MacFor(localIp);
        TeacherAddress = host;
        TeacherName = cp.TeacherName;
        var hello = await _ui.InvokeAsync(() => BuildHello!(localIp.ToString(), mac));
        await ch.SendAsync(MsgType.Hello, hello, studentNonce);

        _channel = ch;
        Log.Info($"Connected to teacher {cp.TeacherName} ({host})");
        _ = _ui.InvokeAsync(() => Connected?.Invoke());

        while (true)
        {
            var env = await ch.ReceiveAsync(ReceiveTimeout);
            if (env.T == MsgType.Ping)
            {
                await ch.SendAsync(MsgType.Pong);
                continue;
            }
            _ = _ui.InvokeAsync(() => CommandReceived?.Invoke(env));
        }
    }

    static string MacFor(IPAddress ip)
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(ip)))
                    return string.Join("-", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
            }
        }
        catch { }
        return "";
    }
}
