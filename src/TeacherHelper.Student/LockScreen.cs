using System.Diagnostics;
using System.Windows.Threading;
using TeacherHelper.Shared;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Student;

/// <summary>One full-screen lock window per monitor, re-asserted on top twice a second.</summary>
sealed class LockScreen
{
    readonly List<LockWindow> _windows = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    LockPayload? _info;
    string? _imagePath;

    public LockScreen() => _timer.Tick += (_, _) => Tick();

    public bool IsShown => _windows.Count > 0;

    /// <summary>After the lock windows were put back on top (the teacher's pointer goes above them).</summary>
    public event Action? Reasserted;

    public void Show(LockPayload info, string? imagePath)
    {
        _info = info;
        _imagePath = imagePath;
        if (!IsShown) CreateWindows();
        foreach (var w in _windows) w.Apply(info, imagePath);
        _timer.Start();
    }

    public void Hide()
    {
        _timer.Stop();
        CloseWindows();
    }

    void CreateWindows()
    {
        foreach (var screen in Screen.AllScreens)
        {
            var w = new LockWindow(screen.Bounds);
            w.Show();
            _windows.Add(w);
        }
        if (_windows.Count > 0) Native.ForceForeground(_windows[0].Handle);
    }

    void CloseWindows()
    {
        foreach (var w in _windows)
        {
            w.AllowClose = true;
            w.Close();
        }
        _windows.Clear();
    }

    void Tick()
    {
        // Monitor plugged in or removed: rebuild.
        if (Screen.AllScreens.Length != _windows.Count && _info is not null)
        {
            CloseWindows();
            Show(_info, _imagePath);
            return;
        }

        foreach (var w in _windows) w.Reassert();
        CloseTaskManager();

        var fg = Native.GetForegroundWindow();
        if (_windows.Count > 0 && _windows.All(w => w.Handle != fg))
            Native.ForceForeground(_windows[0].Handle);
        Reasserted?.Invoke();
    }

    /// <summary>
    /// Fallback for PCs where the DisableTaskMgr policy key is not writable by the user
    /// (best effort: an elevated Task Manager cannot be closed from here).
    /// </summary>
    static void CloseTaskManager()
    {
        foreach (var p in Process.GetProcessesByName("Taskmgr"))
        {
            try { p.Kill(); }
            catch { }
            finally { p.Dispose(); }
        }
    }
}
