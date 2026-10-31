using System.Diagnostics;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>"Run" and power commands. Everything runs as the logged-in student (the agent is not elevated).</summary>
static class StudentActions
{
    public static void Run(RunPayload run)
    {
        var target = Environment.ExpandEnvironmentVariables(run.Target ?? "").Trim();
        if (target.Length == 0) throw new ArgumentException("لا يوجد ما يُشغَّل");

        switch (run.Kind)
        {
            case RunKind.Website:
                // "www.example.com" or a page on the school server ("192.168.1.10/tp") open in the default browser.
                if (!target.Contains("://")) target = "http://" + target;
                Start(new ProcessStartInfo(target) { UseShellExecute = true });
                break;

            case RunKind.Folder:
                if (!Directory.Exists(target)) throw new DirectoryNotFoundException("المجلد غير موجود: " + target);
                Start(new ProcessStartInfo(target) { UseShellExecute = true }); // opens in Explorer
                break;

            case RunKind.Program:
                var args = Environment.ExpandEnvironmentVariables(run.Arguments ?? "");
                var psi = new ProcessStartInfo(target, args) { UseShellExecute = true };
                if (Path.IsPathRooted(target)) psi.WorkingDirectory = Path.GetDirectoryName(target);
                Start(psi);
                break;

            case RunKind.Command:
                // Hidden console; programs started by the command still show their windows.
                Start(new ProcessStartInfo("cmd.exe", "/c " + target)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                });
                break;

            default:
                throw new ArgumentException("نوع غير معروف: " + run.Kind);
        }
    }

    static void Start(ProcessStartInfo psi)
    {
        Log.Info($"Run: {psi.FileName} {psi.Arguments}");
        Process.Start(psi)?.Dispose();
    }

    /// <summary>Uses shutdown.exe: standard users have the shutdown right on workstations.</summary>
    public static void Power(PowerPayload power)
    {
        var args = power.Action switch
        {
            PowerAction.Shutdown => "/s /f /t 0",
            PowerAction.Restart => "/r /f /t 0",
            PowerAction.Logoff => "/l /f",
            _ => throw new ArgumentException("أمر غير معروف: " + power.Action),
        };
        Log.Info($"Power: shutdown {args}");
        using var p = Process.Start(new ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true })!;
        if (p.WaitForExit(10000) && p.ExitCode != 0)
            throw new InvalidOperationException($"shutdown.exe خطأ {p.ExitCode}");
    }
}
