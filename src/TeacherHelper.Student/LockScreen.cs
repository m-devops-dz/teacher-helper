using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeacherHelper.Shared;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Student;

/// <summary>
/// One full-screen lock window per monitor, re-asserted on top twice a second. The windows and the decoded picture
/// are made once (<see cref="Prepare"/>, soon after start) and only hidden on unlock: building them and decoding a
/// 1920 px JPEG took seconds on the slow lab PCs, at every lock.
/// </summary>
sealed class LockScreen
{
    readonly List<LockWindow> _windows = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    LockPayload? _info;
    string? _imagePath;

    // The decoded picture, for this file as last written.
    BitmapSource? _image;
    string? _imageKey;

    public LockScreen() => _timer.Tick += (_, _) => Tick();

    public bool IsShown { get; private set; }

    /// <summary>Builds the (hidden) windows and decodes the picture ahead of the first lock.</summary>
    public void Prepare(string? imagePath)
    {
        if (IsShown) return;
        try
        {
            if (_windows.Count != Screen.AllScreens.Length) CreateWindows();
            var image = Image(imagePath);
            foreach (var w in _windows) w.SetImage(image);
        }
        catch (Exception ex)
        {
            Log.Error("Lock screen could not be prepared", ex);
        }
    }

    /// <summary>After the lock windows were put back on top (the teacher's pointer goes above them).</summary>
    public event Action? Reasserted;

    public void Show(LockPayload info, string? imagePath)
    {
        _info = info;
        _imagePath = imagePath;
        if (_windows.Count != Screen.AllScreens.Length) CreateWindows();
        var image = Image(imagePath);
        foreach (var w in _windows) w.Apply(info, image);
        if (!IsShown)
        {
            IsShown = true;
            foreach (var w in _windows) w.ShowLocked();
            if (_windows.Count > 0) Native.ForceForeground(_windows[0].Handle);
        }
        _timer.Start();
    }

    public void Hide()
    {
        _timer.Stop();
        if (!IsShown) return;
        IsShown = false;
        foreach (var w in _windows) w.HideUnlocked();
    }

    void CreateWindows()
    {
        CloseWindows();
        foreach (var screen in Screen.AllScreens)
        {
            var w = new LockWindow(screen.Bounds);
            w.EnsureHandle(); // the HWND and the visual tree now, shown only when locking
            _windows.Add(w);
        }
    }

    BitmapSource? Image(string? path)
    {
        string? key = null;
        if (path is not null && File.Exists(path))
            key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks + "|" + new FileInfo(path).Length;
        if (key != _imageKey)
        {
            _image = key is null ? null : LockWindow.LoadImage(path!);
            _imageKey = _image is null ? null : key;
        }
        return _image;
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
            IsShown = false;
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
