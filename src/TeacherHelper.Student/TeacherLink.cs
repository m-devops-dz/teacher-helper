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

    volatile byte[] _key;
    readonly string? _fixedHost;
    readonly Dispatcher _ui;
    volatile IPAddress? _discovered;
    volatile int _discoveredPort = Ports.Control;
    volatile SecureChannel? _channel;
    readonly object _sendGate = new();
    Task _sendTail = Task.FromResult(0);

    /// <summary>Last beacon signed with another class password: there is one teacher per LAN, so it is ours.</summary>
    sealed class Foreign
    {
        public IPAddress Address = IPAddress.None;
        public int Port;
        public byte[] BeaconBytes = new byte[0];
        public DateTime Seen;
    }

    volatile Foreign? _foreign;
    DateTime _lastBeacon = DateTime.MinValue;
    volatile TcpClient? _tcp;
    volatile bool _retryNow;

    public TeacherLink(ClassFile cls, Dispatcher ui)
    {
        _key = Crypto.DeriveClassKey(cls.ClassPassword);
        _fixedHost = string.IsNullOrWhiteSpace(cls.TeacherHost) ? null : cls.TeacherHost!.Trim();
        _ui = ui;
    }

    public IPAddress? TeacherAddress { get; private set; }
    public string TeacherName { get; private set; } = "";
    public bool IsConnected => _channel is not null;

    /// <summary>The teacher turned us away: our class password is not the teacher's.</summary>
    public bool PasswordRejected { get; private set; }

    /// <summary>Builds the hello payload on the UI thread; argument is the local IP used for the connection.</summary>
    public Func<string, string, HelloPayload>? BuildHello { get; set; }

    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<Envelope>? CommandReceived;

    /// <summary>The teacher refused our hello (argument: teacher name). Raised for each refused try.</summary>
    public event Action<string>? Rejected;

    public void Start()
    {
        // With a fixed teacher host the beacons are only used to check a password typed after a refusal.
        _ = Task.Run(DiscoveryLoopAsync);
        _ = Task.Run(ConnectLoopAsync);
    }

    /// <summary>
    /// After a refusal: is this the teacher's class password? Checked against the teacher's signed beacon, so a
    /// student can only switch the PC to the teacher's real password, never to one of their own.
    /// Null = no beacon heard (broadcast blocked): the password cannot be checked here.
    /// </summary>
    public bool? MatchesTeacher(string password)
    {
        var f = _foreign;
        if (f is null) return null;
        return Beacon.TryRead(f.BeaconBytes, Crypto.DeriveClassKey(password), out _, out _);
    }

    /// <summary>The class password changed: drop the connection and try again at once with the new key.</summary>
    public void SetKey(byte[] key)
    {
        _key = key;
        _foreign = null;
        _retryNow = true;
        try { _tcp?.Close(); } catch { }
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
                        _lastBeacon = DateTime.Now;
                        if (_fixedHost is not null) continue;
                        _discovered = r.RemoteEndPoint.Address;
                        _discoveredPort = port;
                    }
                    else if (Beacon.TryReadUnverified(r.Buffer, out port, out _))
                    {
                        _foreign = new Foreign { Address = r.RemoteEndPoint.Address, Port = port, BeaconBytes = r.Buffer, Seen = DateTime.Now };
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
            if (host is null && _fixedHost is null && ForeignTeacher() is { } f)
            {
                host = f.Address;
                port = f.Port;
            }
            if (host is null)
            {
                await Task.Delay(1000);
                continue;
            }

            bool rejected = false;
            try
            {
                rejected = !await RunSessionAsync(host, port);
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
            // Turned away: try again rarely, the teacher only needs to keep seeing the tile (or the seat is taken).
            for (int waited = 0; waited < (rejected ? 30000 : 2000) && !_retryNow; waited += 500)
                await Task.Delay(500);
            _retryNow = false;
        }
    }

    /// <summary>A teacher with another password, used only when no beacon with ours was heard lately.</summary>
    Foreign? ForeignTeacher()
    {
        var f = _foreign;
        if (f is null || DateTime.Now - f.Seen > TimeSpan.FromSeconds(10)) return null;
        return DateTime.Now - _lastBeacon > TimeSpan.FromSeconds(10) ? f : null;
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

    /// <summary>
    /// Runs one connection until it fails; returns false when the teacher turned us away (another class password, or
    /// another seat of this PC already connected with the same account): then it is tried again only every 30 s.
    /// </summary>
    async Task<bool> RunSessionAsync(IPAddress host, int port)
    {
        using var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        _tcp = tcp;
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

        // A hello the teacher cannot verify is answered with "denied" (its signature is meaningless to us).
        var first = await ch.ReceiveRawAsync(ReceiveTimeout);
        if (first.T == MsgType.Denied)
        {
            Log.Info($"Teacher {cp.TeacherName} ({host}) refused our class password");
            PasswordRejected = true;
            _ = _ui.InvokeAsync(() => Rejected?.Invoke(cp.TeacherName));
            return false;
        }
        ch.Verify(first);

        PasswordRejected = false;
        _channel = ch;
        Log.Info($"Connected to teacher {cp.TeacherName} ({host})");
        _ = _ui.InvokeAsync(() => Connected?.Invoke());

        for (var next = first; ; next = await ch.ReceiveAsync(ReceiveTimeout))
        {
            var env = next; // the lambda below must not see the next message
            if (env.T == MsgType.Ping)
            {
                await ch.SendAsync(MsgType.Pong);
                continue;
            }
            if (env.T == MsgType.Duplicate)
            {
                Log.Info("Another seat of this PC is connected with the same Windows account; trying again later");
                return false;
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
