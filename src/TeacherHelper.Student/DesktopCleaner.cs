using System.Diagnostics;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// "Clean desktop": closes every open program and File Explorer window so the next group finds a clean PC.
/// Programs are first asked to close, then killed (so "Save changes?" prompts cannot block the cleanup).
/// </summary>
static class DesktopCleaner
{
    /// <summary>Shell and system processes whose windows are never closed.</summary>
    static readonly string[] AlwaysProtected =
    {
        "explorer", "TeacherHelper.Student", "TeacherHelper.Teacher", "ffplay", "ffmpeg",
        "ShellExperienceHost", "StartMenuExperienceHost", "SearchApp", "SearchHost", "SearchUI",
        "TextInputHost", "LockApp", "dwm", "csrss", "winlogon", "sihost", "ctfmon", "SecurityHealthSystray",
    };

    const string ExplorerFolderClass = "CabinetWClass";

    public static async Task<int> CleanAsync(CleanPayload request)
    {
        var protectedNames = new HashSet<string>(AlwaysProtected.Concat(request.Protected), StringComparer.OrdinalIgnoreCase);
        int session = Process.GetCurrentProcess().SessionId;
        int me = Process.GetCurrentProcess().Id;
        var toKill = new HashSet<int>();
        int closed = 0;

        // 1) Politely close every visible window (File Explorer folders included, without killing the shell).
        foreach (var window in Native.GetAppWindows())
        {
            var hwnd = window.Hwnd;
            int pid = window.Pid;
            if (pid == me) continue;
            var name = ProcessNameOf(pid);
            if (name is null) continue;

            if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            {
                if (Native.GetClassName(hwnd) == ExplorerFolderClass)
                {
                    Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    closed++;
                }
                continue;
            }
            if (protectedNames.Contains(name)) continue;

            Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            toKill.Add(pid);
            closed++;
        }

        // 2) Give them a moment, then kill whatever is still running (e.g. waiting on "Save changes?").
        await Task.Delay(TimeSpan.FromSeconds(3));
        foreach (var pid in toKill) Kill(pid);

        // 3) Known programs are closed even if they have no visible window (minimized to tray, background...).
        foreach (var name in request.AlwaysClose)
        {
            if (string.IsNullOrWhiteSpace(name) || protectedNames.Contains(name)) continue;
            foreach (var p in Process.GetProcessesByName(TrimExe(name)))
            {
                if (p.SessionId == session && p.Id != me)
                {
                    Kill(p.Id);
                    closed++;
                }
                p.Dispose();
            }
        }

        Log.Info($"Desktop cleaned, {closed} windows/programs closed");
        return closed;
    }

    static string TrimExe(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name.Trim();

    static string? ProcessNameOf(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    static void Kill(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!p.HasExited) p.Kill();
        }
        catch { }
    }
}
