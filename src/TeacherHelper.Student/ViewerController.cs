using System.Diagnostics;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Shows the teacher's screen with ffplay: full screen, above every other program, restarted if it is closed.
/// The video arrives through <see cref="Write"/> (ffplay reads it from its standard input).
/// </summary>
sealed class ViewerController
{
    const string ProcessName = "ffplay";
    const int MaxQuickFailures = 5;

    readonly StudentConfig _config;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly object _gate = new();
    bool _active;
    /// <summary>The teacher's pointer, when it is sent apart from the video.</summary>
    ShareCursorOverlay? _cursor;
    bool _separateCursor;
    Process? _proc;
    Stream? _input;
    DateTime _launchedAt;
    DateTime _nextLaunch;
    int _quickFailures;

    public ViewerController(StudentConfig config)
    {
        _config = config;
        _timer.Tick += (_, _) => Tick();
    }

    public bool IsViewing => _active;

    /// <summary>Also gets every byte of the video (kept for "watch again").</summary>
    public ShareRecorder? Recorder { get; set; }

    /// <summary>Raised when viewing stops on its own (ffplay keeps failing).</summary>
    public event Action<string>? Failed;

    public string? ExePath
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_config.FfplayPath) && File.Exists(_config.FfplayPath))
                return _config.FfplayPath;
            var local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffplay.exe");
            return File.Exists(local) ? local : null;
        }
    }

    public bool Start(SharePayload share)
    {
        if (ExePath is null) return false;
        _active = true;
        _quickFailures = 0;
        KillAll();
        Launch();
        _timer.Start();
        _separateCursor = share.SeparateCursor;
        if (_separateCursor)
        {
            _cursor ??= new ShareCursorOverlay();
            _cursor.Begin(share.ScreenWidth, share.ScreenHeight);
        }
        else
        {
            _cursor?.End();
        }
        return true;
    }

    public void Stop()
    {
        _active = false;
        _timer.Stop();
        lock (_gate) _input = null;
        KillAll();
        _cursor?.End();
    }

    /// <summary>A pointer picture, received once per share before the positions that use it.</summary>
    public void AddCursorShape(CursorShapePayload shape)
    {
        _cursor ??= new ShareCursorOverlay();
        _cursor.AddShape(shape);
    }

    public void MoveCursor(ShareCursorPayload p)
    {
        if (_active && _separateCursor) _cursor?.Update(p);
    }

    /// <summary>Feeds MPEG-TS bytes to the player. Called from the receive thread; never throws.</summary>
    public void Write(byte[] buffer, int offset, int count)
    {
        Recorder?.Write(buffer, offset, count);
        Stream? input;
        lock (_gate) input = _input;
        if (input is null) return;
        try
        {
            input.Write(buffer, offset, count);
        }
        catch
        {
            // ffplay was closed; Tick() starts a new one and the stream resumes at the next key frame.
            lock (_gate)
                if (_input == input) _input = null;
        }
    }

    void Launch()
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error",
            // Low latency: drop late frames, follow the incoming data instead of timestamps, and probe as little as
            // possible. No "-fflags nobuffer": it throws away the packets read while probing, i.e. the first key
            // frame, so the picture only appeared at the next one (2.3 s instead of 0.3 s after "share").
            "-flags", "low_delay", "-framedrop", "-sync", "ext",
            "-probesize", "32", "-analyzeduration", "0",
        };
        // Show each frame as soon as it is decoded. From a pipe ffplay paces frames by their timestamps at exactly
        // 1x and never speeds up, so anything already buffered when the first picture appeared (or after a Wi-Fi
        // stall) stayed as permanent delay. Only ffplay builds from 1.3.58 have the setpts filter; an older one
        // (e.g. a custom FfplayPath) would refuse to start with it.
        if (SupportsSetpts(ExePath!)) args.AddRange(new[] { "-vf", "setpts=0" });
        args.AddRange(new[]
        {
            "-an", "-fs", "-noborder", "-alwaysontop", "-window_title", "TeacherScreen",
            "-f", "mpegts", "-i", "pipe:0",
        });
        args.AddRange(_config.FfplayExtraArgs);

        var psi = new ProcessStartInfo(ExePath!, ProcessArgs.Join(args))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            CreateNoWindow = true, // ffplay is a console program; only its video window should appear
        };
        try
        {
            var proc = Process.Start(psi)!;
            lock (_gate)
            {
                _proc = proc;
                _input = proc.StandardInput.BaseStream;
            }
            _launchedAt = DateTime.Now;
            Log.Info("ffplay started");
        }
        catch (Exception ex)
        {
            Log.Error("ffplay could not be started", ex);
            _proc = null;
        }
        _nextLaunch = DateTime.Now.AddSeconds(3);
    }

    void Tick()
    {
        if (!_active) return;

        if (_proc is null || _proc.HasExited)
        {
            if (DateTime.Now < _nextLaunch) return;
            if (DateTime.Now - _launchedAt > TimeSpan.FromSeconds(15))
                _quickFailures = 0;
            else if (++_quickFailures >= MaxQuickFailures)
            {
                Log.Error("ffplay keeps exiting; giving up");
                Stop();
                Failed?.Invoke(L.T("تعذر عرض شاشة الأستاذ على هذا الحاسوب"));
                return;
            }
            Launch();
            return;
        }

        // Keep the player above all other programs and in the foreground.
        var pid = _proc.Id;
        IntPtr main = IntPtr.Zero;
        foreach (var window in Native.GetAppWindows())
        {
            if (window.Pid != pid) continue;
            Native.MakeTopmost(window.Hwnd);
            if (main == IntPtr.Zero) main = window.Hwnd;
        }
        if (main != IntPtr.Zero && Native.GetForegroundWindow() != main)
            Native.ForceForeground(main);
        if (_separateCursor) _cursor?.Raise();
        Raised?.Invoke();
    }

    /// <summary>The player was just put back above every window: what must stay above it goes up again.</summary>
    public event Action? Raised;

    static string? _setptsExe;
    static bool _setpts;

    /// <summary>Asks the ffplay once (per path) whether it has the setpts filter.</summary>
    static bool SupportsSetpts(string exe)
    {
        if (_setptsExe == exe) return _setpts;
        bool found = false;
        try
        {
            var psi = new ProcessStartInfo(exe, "-hide_banner -filters")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            _ = p.StandardError.ReadToEndAsync();
            var read = p.StandardOutput.ReadToEndAsync();
            if (p.WaitForExit(5000))
                found = read.Result.Split('\n').Any(l => l.Contains(" setpts "));
            else
                p.Kill();
        }
        catch (Exception ex)
        {
            Log.Info($"ffplay filter check failed: {ex.Message}");
        }
        Log.Info($"ffplay setpts filter: {(found ? "yes" : "no (frames paced by timestamps)")}");
        _setptsExe = exe;
        _setpts = found;
        return found;
    }

    static void KillAll()
    {
        foreach (var p in Process.GetProcessesByName(ProcessName))
        {
            try { p.Kill(); }
            catch { }
            finally { p.Dispose(); }
        }
    }
}
