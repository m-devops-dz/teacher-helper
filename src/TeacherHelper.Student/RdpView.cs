using System.Drawing;
using System.Windows.Forms;
using RDPCOMAPILib;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Experimental (exp/rdp-sharing): shows the teacher's screen received through the Windows Desktop Sharing API (RDP)
/// instead of ffplay: a full-screen window above every other program, view only, scaled to this screen.
/// Reconnects by itself (2, 4, 8 … 30 s apart) when the connection drops, without hammering a weak Wi-Fi.
/// Must be used on the UI thread.
/// </summary>
sealed class RdpView
{
    /// <summary>The RDP viewer ActiveX control (RDPViewer class of rdpencom.dll), hosted without a designer.</summary>
    sealed class ViewerHost : AxHost
    {
        public ViewerHost() : base("32be5ed2-5c86-480f-a914-0ff8885a1b3f") { }
        public RDPViewer Viewer => (RDPViewer)GetOcx();
    }

    Form? _form;
    ViewerHost? _host;
    SharePayload? _share;
    readonly System.Windows.Forms.Timer _retry = new();
    int _failures;

    public RdpView()
    {
        _retry.Tick += (_, _) =>
        {
            _retry.Stop();
            if (_share is not null) Connect();
        };
    }

    public bool IsViewing => _share is not null;

    public void Start(SharePayload share)
    {
        Stop();
        _share = share;
        _failures = 0;
        var bounds = Screen.PrimaryScreen.Bounds;
        _form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Bounds = bounds,
            TopMost = true,
            ShowInTaskbar = false,
            BackColor = Color.Black,
            Text = L.AppName,
        };
        _host = new ViewerHost { Dock = DockStyle.Fill };
        _form.Controls.Add(_host);
        _form.Show();
        _form.Activate();

        var viewer = _host.Viewer;
        viewer.OnConnectionEstablished += () =>
        {
            _failures = 0;
            Log.Info("RDP view: connected");
        };
        viewer.OnConnectionFailed += () => Retry("connection failed");
        viewer.OnConnectionTerminated += (reason, info) => Retry($"connection ended ({reason}, {info})");
        viewer.OnError += error => Log.Error($"RDP view error: {error}");
        viewer.SmartSizing = true; // the teacher's screen scaled to this one
        viewer.DisconnectedText = L.T("جارٍ الاتصال بشاشة الأستاذ…");
        Connect();
    }

    void Connect()
    {
        if (_share is null || _host is null) return;
        try
        {
            _host.Viewer.Connect(_share.RdpInvitation, Environment.MachineName, _share.RdpPassword);
            Log.Info("RDP view: connecting");
        }
        catch (Exception ex)
        {
            Log.Error("RDP view: connect failed", ex);
            Retry(ex.Message);
        }
    }

    void Retry(string why)
    {
        if (_share is null) return;
        _failures++;
        var seconds = Math.Min(30, 1 << Math.Min(_failures, 5)); // 2, 4, 8, 16, 30 s
        Log.Info($"RDP view: {why}; retry in {seconds} s");
        _retry.Interval = seconds * 1000;
        _retry.Stop();
        _retry.Start();
    }

    public void Stop()
    {
        _share = null;
        _retry.Stop();
        var host = _host;
        var form = _form;
        _host = null;
        _form = null;
        if (host is not null)
        {
            try { host.Viewer.Disconnect(); } catch { }
        }
        try { form?.Close(); form?.Dispose(); }
        catch (Exception ex) { Log.Error("RDP view close failed", ex); }
    }
}
