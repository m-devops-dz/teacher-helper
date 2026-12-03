using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using RDPCOMAPILib;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Experimental (exp/rdp-sharing): shares the teacher's screen through the Windows Desktop Sharing API (rdpencom.dll,
/// the engine behind Remote Assistance) instead of FFmpeg + H.264. RDP sends only the parts of the screen that
/// change, keeps text sharp and caches what was already sent, so a still screen costs almost nothing on the network;
/// each student gets its own connection and simply receives fewer updates when its Wi-Fi is slow.
///
/// RDP has no bandwidth limit of its own (its capture-interval property changes nothing): on a fast network a moving
/// picture took 13–19 Mbps per PC, which would crowd out every other PC, cabled or not. So RDP listens on an internal
/// port and the students reach it through <see cref="Relay"/>, which passes the bytes unchanged (RDP's own encryption
/// stays end to end) but paces what goes to each PC; RDP sees a slower link and sends fewer updates, as on slow Wi-Fi.
/// No administrator rights or Windows QoS policy are needed.
///
/// Must be used on the UI (STA) thread: the COM object raises its events there.
/// </summary>
sealed class RdpSharer
{
    /// <summary>Where RDP itself listens; students connect to <see cref="Ports.RdpShare"/> (the relay).</summary>
    const int InternalPort = Ports.RdpShare + 1;

    RDPSession? _session;
    Relay? _relay;
    int _attendees;

    public bool IsRunning => _session is not null;

    /// <summary>Invitation (connection string, pointing at the relay) and password of the share in progress.</summary>
    public string Invitation { get; private set; } = "";
    public string Password { get; private set; } = "";

    public int Attendees => _attendees;

    /// <param name="capKbps">Most each student receives (kilobits per second): the quality preset's bitrate.</param>
    /// <param name="lowColor">Use 8-bit color (faster on weak Wi-Fi) instead of 16-bit.</param>
    public void Start(int capKbps, bool lowColor = false)
    {
        Stop();
        var session = new RDPSession();
        Relay? relay = null;
        try
        {
            session.OnAttendeeConnected += OnAttendeeConnected;
            session.OnAttendeeDisconnected += _ =>
            {
                Interlocked.Decrement(ref _attendees);
                Log.Info($"RDP share: a viewer left ({_attendees} left)");
            };
            // View only: a student asking for control is ignored (the level stays VIEW).
            session.OnControlLevelChangeRequest += (attendee, level) =>
                Log.Info($"RDP share: control request ({level}) from {Name(attendee)} refused");
            session.OnError += error => Log.Error($"RDP share error: {error}");

            session.colordepth = lowColor ? 8 : 16; // 16-bit: half of 24/32-bit; 8-bit: faster on weak Wi-Fi
            session.Properties["PortId"] = InternalPort;
            session.Properties["DefaultAttendeeControlLevel"] = (int)CTRL_LEVEL.CTRL_LEVEL_VIEW;
            session.Open();

            relay = new Relay(capKbps);
            Password = Crypto.NewNonce();
            // 100 viewers at most per invitation (a class, plus PCs that reconnect).
            var invitation = session.Invitations.CreateInvitation(null, "class", Password, 100);
            // The invitation lists every local address with RDP's port: send the students to the relay instead.
            Invitation = invitation.ConnectionString.Replace($"P=\"{InternalPort}\"", $"P=\"{Ports.RdpShare}\"");
            _session = session;
            _relay = relay;
            _attendees = 0;
            Log.Info($"RDP share open: relay on port {Ports.RdpShare}, at most {capKbps} kbps per student, {session.colordepth}-bit color");
        }
        catch
        {
            relay?.Dispose();
            Release(session);
            throw;
        }
    }

    void OnAttendeeConnected(object attendee)
    {
        Interlocked.Increment(ref _attendees);
        try
        {
            ((IRDPSRAPIAttendee)attendee).ControlLevel = CTRL_LEVEL.CTRL_LEVEL_VIEW;
        }
        catch (Exception ex)
        {
            Log.Error("RDP share: could not set view-only", ex);
        }
        Log.Info($"RDP share: {Name(attendee)} is watching ({_attendees} viewers)");
    }

    static string Name(object attendee)
    {
        try { return ((IRDPSRAPIAttendee)attendee).RemoteName; }
        catch { return "?"; }
    }

    public void Stop()
    {
        var session = _session;
        _session = null;
        _relay?.Dispose();
        _relay = null;
        Invitation = Password = "";
        if (session is null) return;
        try { session.Close(); }
        catch (Exception ex) { Log.Error("RDP share close failed", ex); }
        Release(session);
        Log.Info("RDP share closed");
    }

    static void Release(object com)
    {
        try { Marshal.FinalReleaseComObject(com); } catch { }
    }

    /// <summary>
    /// Forwards each student's connection to RDP's internal port, pacing the teacher → student direction to
    /// <c>capKbps</c> (token bucket, ~0.25 s burst). The student → teacher direction (acknowledgements) is not paced.
    /// </summary>
    sealed class Relay : IDisposable
    {
        readonly TcpListener _listener;
        readonly int _bytesPerSecond;
        readonly List<TcpClient> _open = new();
        volatile bool _disposed;

        public Relay(int capKbps)
        {
            _bytesPerSecond = Math.Max(16, capKbps) * 1000 / 8;
            _listener = NetUtil.Listen(Ports.RdpShare);
            _ = Task.Run(AcceptLoopAsync);
        }

        async Task AcceptLoopAsync()
        {
            while (!_disposed)
            {
                TcpClient student;
                try { student = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch
                {
                    if (_disposed) return;
                    await Task.Delay(500).ConfigureAwait(false);
                    continue;
                }
                _ = Task.Run(() => ServeAsync(student));
            }
        }

        async Task ServeAsync(TcpClient student)
        {
            // A small receive window towards RDP: when the pacing holds data back, RDP must feel it at once (and send
            // fewer, newer updates) instead of queueing seconds of picture in Windows' buffers (measured: 5–6 s late).
            var rdp = new TcpClient { ReceiveBufferSize = 8 * 1024 };
            lock (_open) { _open.Add(student); _open.Add(rdp); }
            try
            {
                student.NoDelay = rdp.NoDelay = true;
                student.SendBufferSize = 16 * 1024;
                // RDP listens on the machine's addresses, not on loopback: reach it through the address the student used.
                var local = (IPEndPoint)student.Client.LocalEndPoint;
                await rdp.ConnectAsync(local.Address, InternalPort).ConfigureAwait(false);
                var down = PumpAsync(rdp.GetStream(), student.GetStream(), paced: true);
                var up = PumpAsync(student.GetStream(), rdp.GetStream(), paced: false);
                await Task.WhenAny(down, up).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!_disposed) Log.Info($"RDP relay: {student.Client.RemoteEndPoint} ended: {ex.Message}");
            }
            finally
            {
                try { student.Close(); } catch { }
                try { rdp.Close(); } catch { }
                lock (_open) { _open.Remove(student); _open.Remove(rdp); }
            }
        }

        async Task PumpAsync(NetworkStream from, NetworkStream to, bool paced)
        {
            var buffer = new byte[paced ? 8 * 1024 : 16 * 1024];
            var clock = Stopwatch.StartNew();
            // Steady-state burst: 0.25 s. Start with a larger one-time burst (at least 256 KB or 2 s) so the RDP
            // handshake and initial full-screen frame are not throttled for ~5 s on connect.
            double maxBurst = _bytesPerSecond / 4.0;
            double tokens = Math.Max(_bytesPerSecond * 2.0, 256 * 1024);
            // Only sleep once debt reaches one Windows timer tick (~16 ms) so Task.Delay does not round 1-5 ms
            // sleeps up to 15.6 ms and starve throughput.
            double minSleepDebt = _bytesPerSecond * 0.016;
            double last = 0;
            int n;
            while ((n = await from.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                if (paced)
                {
                    double now = clock.Elapsed.TotalSeconds;
                    double earned = (now - last) * _bytesPerSecond;
                    tokens = tokens < maxBurst ? Math.Min(maxBurst, tokens + earned) : tokens;
                    last = now;
                    tokens -= n;
                    if (tokens < -minSleepDebt)
                        await Task.Delay(TimeSpan.FromSeconds(-tokens / _bytesPerSecond)).ConfigureAwait(false);
                }
                await to.WriteAsync(buffer, 0, n).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            try { _listener.Stop(); } catch { }
            lock (_open)
            {
                foreach (var c in _open) try { c.Close(); } catch { }
                _open.Clear();
            }
        }
    }
}
