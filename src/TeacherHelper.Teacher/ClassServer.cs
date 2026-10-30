using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>A connected, authenticated student PC.</summary>
sealed class StudentSession
{
    readonly TcpClient _tcp;
    readonly SecureChannel _channel;

    public StudentSession(TcpClient tcp, SecureChannel channel, HelloPayload hello)
    {
        _tcp = tcp;
        _channel = channel;
        Hello = hello;
        RemoteIp = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address.MapToIPv4();
        LocalIp = ((IPEndPoint)tcp.Client.LocalEndPoint!).Address.MapToIPv4();
    }

    public HelloPayload Hello { get; }
    public IPAddress RemoteIp { get; }

    /// <summary>The teacher address this student reached us on — what Moonlight must connect to.</summary>
    public IPAddress LocalIp { get; }

    public bool Closed { get; private set; }

    public async Task<bool> SendAsync(string type, object? payload = null)
    {
        if (Closed) return false;
        try
        {
            await _channel.SendAsync(type, payload);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Send {type} to {Hello.PcName} failed", ex);
            Close();
            return false;
        }
    }

    public void Close()
    {
        Closed = true;
        try { _tcp.Close(); } catch { }
    }
}

/// <summary>
/// Broadcasts the discovery beacon and accepts student connections. Events are raised on the UI dispatcher.
/// </summary>
sealed class ClassServer
{
    static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(20);

    readonly byte[] _key;
    readonly string _teacherName;
    readonly Dispatcher _ui;
    TcpListener? _listener;

    public ClassServer(string classPassword, string teacherName, Dispatcher ui)
    {
        _key = Crypto.DeriveClassKey(classPassword);
        _teacherName = teacherName;
        _ui = ui;
    }

    public event Action<StudentSession>? SessionOpened;
    public event Action<StudentSession>? SessionClosed;
    public event Action<StudentSession, Envelope>? MessageReceived;

    public void Start()
    {
        _listener = new TcpListener(IPAddress.Any, Ports.Control);
        _listener.Start();
        Log.Info($"Listening for students on TCP {Ports.Control}");
        _ = Task.Run(AcceptLoopAsync);
        _ = Task.Run(BeaconLoopAsync);
    }

    async Task AcceptLoopAsync()
    {
        while (true)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync();
                _ = Task.Run(() => HandleClientAsync(client));
            }
            catch (Exception ex)
            {
                Log.Error("Accept failed", ex);
                await Task.Delay(1000);
            }
        }
    }

    async Task HandleClientAsync(TcpClient tcp)
    {
        StudentSession? session = null;
        try
        {
            tcp.NoDelay = true;
            var ch = new SecureChannel(tcp.GetStream(), _key, isTeacher: true);
            var teacherNonce = Crypto.NewNonce();
            await ch.SendAsync(MsgType.Challenge, new ChallengePayload(teacherNonce, _teacherName));

            var first = await ch.ReceiveRawAsync(TimeSpan.FromSeconds(10));
            if (first.T != MsgType.Hello || string.IsNullOrEmpty(first.N))
                throw new InvalidDataException("Expected hello");
            ch.EstablishSession(teacherNonce, first.N);
            ch.Verify(first);

            session = new StudentSession(tcp, ch, first.Data<HelloPayload>());
            Log.Info($"Student {session.Hello.PcName} connected from {session.RemoteIp}");
            var s = session;
            await _ui.InvokeAsync(() => SessionOpened?.Invoke(s));
            _ = PingLoopAsync(session);

            while (true)
            {
                var env = await ch.ReceiveAsync(ReceiveTimeout);
                if (env.T == MsgType.Pong) continue;
                _ = _ui.InvokeAsync(() => MessageReceived?.Invoke(s, env));
            }
        }
        catch (Exception ex)
        {
            var who = session?.Hello.PcName ?? tcp.Client.RemoteEndPoint?.ToString();
            Log.Info($"Connection with {who} ended: {ex.Message}");
        }
        finally
        {
            session?.Close();
            tcp.Dispose();
            if (session is not null)
            {
                var s = session;
                _ = _ui.InvokeAsync(() => SessionClosed?.Invoke(s));
            }
        }
    }

    static async Task PingLoopAsync(StudentSession session)
    {
        while (!session.Closed)
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            await session.SendAsync(MsgType.Ping);
        }
    }

    async Task BeaconLoopAsync()
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        var packet = Beacon.Create(_key, Ports.Control, _teacherName);
        while (true)
        {
            foreach (var target in BroadcastAddresses())
            {
                try { await udp.SendAsync(packet, packet.Length, new IPEndPoint(target, Ports.Discovery)); }
                catch { /* interface went down; ignore */ }
            }
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }

    /// <summary>Global broadcast plus each subnet's directed broadcast (some routers only forward the latter).</summary>
    static IEnumerable<IPAddress> BroadcastAddresses()
    {
        yield return IPAddress.Broadcast;
        foreach (var ip in LocalAddresses(withMask: true))
        {
            var addr = ip.Address.GetAddressBytes();
            var mask = ip.IPv4Mask.GetAddressBytes();
            var bc = new byte[4];
            for (int i = 0; i < 4; i++) bc[i] = (byte)(addr[i] | ~mask[i]);
            yield return new IPAddress(bc);
        }
    }

    public static IEnumerable<UnicastIPAddressInformation> LocalAddresses(bool withMask = false)
    {
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch { yield break; }

        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (var u in nic.GetIPProperties().UnicastAddresses)
            {
                if (u.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (u.Address.GetAddressBytes() is [169, 254, ..]) continue; // link-local (no DHCP), unreachable

                if (withMask && u.IPv4Mask is null) continue;
                yield return u;
            }
        }
    }
}
