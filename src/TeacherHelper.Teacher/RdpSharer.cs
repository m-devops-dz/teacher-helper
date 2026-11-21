using System.Runtime.InteropServices;
using RDPCOMAPILib;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Experimental (exp/rdp-sharing): shares the teacher's screen through the Windows Desktop Sharing API (rdpencom.dll,
/// the engine behind Remote Assistance) instead of FFmpeg + H.264. RDP sends only the parts of the screen that
/// change, keeps text sharp and caches what was already sent, so a still screen costs almost nothing on the network;
/// each student gets its own connection and simply receives fewer updates when its Wi-Fi is slow.
/// Must be used on the UI (STA) thread: the COM object raises its events there.
/// </summary>
sealed class RdpSharer
{
    RDPSession? _session;
    int _attendees;

    public bool IsRunning => _session is not null;

    /// <summary>Invitation (connection string) and password of the share in progress.</summary>
    public string Invitation { get; private set; } = "";
    public string Password { get; private set; } = "";

    public int Attendees => _attendees;

    public void Start()
    {
        Stop();
        var session = new RDPSession();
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

            session.colordepth = 16; // half the data of 24/32-bit; text and UI look the same
            session.Properties["PortId"] = Ports.RdpShare;
            session.Properties["DefaultAttendeeControlLevel"] = (int)CTRL_LEVEL.CTRL_LEVEL_VIEW;
            session.Open();

            Password = Crypto.NewNonce();
            // 100 viewers at most per invitation (a class, plus PCs that reconnect).
            var invitation = session.Invitations.CreateInvitation(null, "class", Password, 100);
            Invitation = invitation.ConnectionString;
            _session = session;
            _attendees = 0;
            Log.Info($"RDP share open on port {Ports.RdpShare}");
        }
        catch
        {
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
}
