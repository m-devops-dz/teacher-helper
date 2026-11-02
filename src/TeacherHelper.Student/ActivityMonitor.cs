using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Tells the teacher how long the student has not touched the keyboard or mouse and which program is in front,
/// so a student who is stuck or off task shows on the teacher's screen; also when nobody sees this session (a stopped
/// multiseat seat). Checked every 10 s, sent only when the idle time crosses a step (1, 3, 5, 10, 20 min), the program
/// changes or the seat stops / starts: almost nothing on the Wi-Fi.
/// </summary>
sealed class ActivityMonitor
{
    static readonly int[] IdleSteps = { 60, 180, 300, 600, 1200 };

    readonly Action<ActivityPayload> _send;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    int _lastStep = -1;
    string? _lastApp;
    bool _lastDisconnected;

    public ActivityMonitor(Action<ActivityPayload> send)
    {
        _send = send;
        _timer.Tick += (_, _) => Check(force: false);
    }

    public void Start() => _timer.Start();

    /// <summary>After reconnecting: the teacher has nothing yet.</summary>
    public void SendNow() => Check(force: true);

    void Check(bool force)
    {
        try
        {
            int idle = IdleSeconds();
            int step = IdleSteps.Count(s => idle >= s);
            bool disconnected = ShellLauncher.SessionDisconnected;
            var app = disconnected ? null : ForegroundApp();
            if (!force && step == _lastStep && app == _lastApp && disconnected == _lastDisconnected) return;
            if (disconnected != _lastDisconnected) Log.Info(disconnected ? "Session disconnected (seat stopped)" : "Session connected again");
            _lastStep = step;
            _lastApp = app;
            _lastDisconnected = disconnected;
            _send(new ActivityPayload { IdleSeconds = idle, ForegroundApp = app, Disconnected = disconnected });
        }
        catch (Exception ex)
        {
            Log.Info($"Activity check failed: {ex.Message}");
        }
    }

    static int IdleSeconds()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
        if (!GetLastInputInfo(ref info)) return 0;
        return (int)(unchecked((uint)Environment.TickCount - info.Time) / 1000);
    }

    /// <summary>"winword — Document1 - Word", at most 80 characters.</summary>
    static string? ForegroundApp()
    {
        var h = Native.GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(h, out uint pid);
        string name;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            name = p.ProcessName;
        }
        catch
        {
            return null;
        }
        if (pid == (uint)Process.GetCurrentProcess().Id) return null; // lock screen, quiz: ours
        var title = Native.GetWindowText(h).Trim();
        var text = title.Length > 0 ? $"{name} — {title}" : name;
        return text.Length > 80 ? text.Substring(0, 80) : text;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInputInfo info);
}
