using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Runs Moonlight to show the teacher's screen full screen and on top, restarting it if the student closes it.
/// Stopping only kills the local Moonlight; "moonlight quit" would end the Sunshine session for the whole class.
/// </summary>
sealed class MoonlightController
{
    const string ProcessName = "Moonlight";
    const int MaxQuickFailures = 5;

    readonly StudentConfig _config;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    SharePayload? _share;
    Process? _proc;
    DateTime _launchedAt;
    DateTime _nextLaunch;
    int _quickFailures;

    public MoonlightController(StudentConfig config)
    {
        _config = config;
        _timer.Tick += (_, _) => Tick();
    }

    public bool IsViewing => _share is not null;

    /// <summary>Raised when viewing stops on its own (Moonlight keeps failing).</summary>
    public event Action<string>? Failed;

    public string? ExePath
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_config.MoonlightPath) && File.Exists(_config.MoonlightPath))
                return _config.MoonlightPath;
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var p = Path.Combine(Environment.GetFolderPath(root), "Moonlight Game Streaming", "Moonlight.exe");
                if (File.Exists(p)) return p;
            }
            return null;
        }
    }

    public bool Start(SharePayload share)
    {
        if (ExePath is null) return false;
        _share = share;
        _quickFailures = 0;
        KillAll();
        Launch();
        _timer.Start();
        return true;
    }

    public void Stop()
    {
        _share = null;
        _timer.Stop();
        KillAll();
    }

    public async Task<(bool Ok, string? Error)> PairAsync(string host, string pin)
    {
        var exe = ExePath;
        if (exe is null) return (false, "Moonlight غير مثبت");
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add("pair");
            psi.ArgumentList.Add(host);
            psi.ArgumentList.Add("--pin");
            psi.ArgumentList.Add(pin);
            using var p = Process.Start(psi)!;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await p.WaitForExitAsync(cts.Token);
            Log.Info($"moonlight pair exited with {p.ExitCode}");
            return p.ExitCode == 0 ? (true, null) : (false, $"فشل الإقران (رمز {p.ExitCode})");
        }
        catch (OperationCanceledException)
        {
            KillAll();
            return (false, "انتهت مهلة الإقران");
        }
        catch (Exception ex)
        {
            Log.Error("Pairing failed", ex);
            return (false, ex.Message);
        }
    }

    void Launch()
    {
        var share = _share!;
        var psi = new ProcessStartInfo(ExePath!) { UseShellExecute = false };
        foreach (var arg in new[]
                 {
                     "stream", share.Host, share.App,
                     "--resolution", $"{share.Width}x{share.Height}",
                     "--fps", share.Fps.ToString(),
                     "--bitrate", share.BitrateKbps.ToString(),
                     "--display-mode", "borderless",
                     "--audio-on-host",
                     "--capture-system-keys", "never",
                 })
            psi.ArgumentList.Add(arg);
        foreach (var arg in _config.MoonlightExtraArgs) psi.ArgumentList.Add(arg);

        try
        {
            _proc = Process.Start(psi);
            _launchedAt = DateTime.Now;
            Log.Info($"Moonlight started for {share.Host} ({share.Width}x{share.Height}@{share.Fps}, {share.BitrateKbps} Kbps)");
        }
        catch (Exception ex)
        {
            Log.Error("Moonlight could not be started", ex);
            _proc = null;
        }
        _nextLaunch = DateTime.Now.AddSeconds(5);
    }

    void Tick()
    {
        if (_share is null) return;

        if (_proc is null || _proc.HasExited)
        {
            if (DateTime.Now < _nextLaunch) return;
            if (DateTime.Now - _launchedAt > TimeSpan.FromSeconds(15))
                _quickFailures = 0;
            else if (++_quickFailures >= MaxQuickFailures)
            {
                Log.Error("Moonlight keeps exiting; giving up");
                Stop();
                Failed?.Invoke("تعذر عرض شاشة الأستاذ — تحقق من الإقران ومن تشغيل Sunshine");
                return;
            }
            Launch();
            return;
        }

        // Keep every Moonlight window above all other programs.
        var pid = _proc.Id;
        IntPtr main = IntPtr.Zero;
        foreach (var (hwnd, wpid) in Native.GetAppWindows())
        {
            if (wpid != pid) continue;
            Native.MakeTopmost(hwnd);
            if (main == IntPtr.Zero) main = hwnd;
        }
        if (main != IntPtr.Zero && Native.GetForegroundWindow() != main)
            Native.ForceForeground(main);
    }

    static void KillAll()
    {
        foreach (var p in Process.GetProcessesByName(ProcessName))
        {
            try { p.Kill(entireProcessTree: true); }
            catch { }
            finally { p.Dispose(); }
        }
    }
}
