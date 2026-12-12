using System.Diagnostics;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// "Run" and power commands. Websites, folders and programs open with the student's normal rights
/// (<see cref="ShellLauncher"/>); a command runs as the agent, i.e. as administrator when the account is one.
/// </summary>
static class StudentActions
{
    public static void Run(RunPayload run)
    {
        var target = Environment.ExpandEnvironmentVariables(run.Target ?? "").Trim();
        // Explorer's "Copy as path" (Windows 10/11) adds quotes, and Path.* throws on them under .NET 4.5.
        if (run.Kind is RunKind.Program or RunKind.Folder) target = target.Trim('"').Trim();
        if (target.Length == 0) throw new ArgumentException(L.T("لا يوجد ما يُشغَّل"));

        switch (run.Kind)
        {
            case RunKind.Website:
                // "www.example.com" or a page on the school server ("192.168.1.10/tp") open in the default browser.
                if (!target.Contains("://")) target = "http://" + target;
                ShellLauncher.Open(target);
                break;

            case RunKind.Folder:
                if (!Directory.Exists(target)) throw new DirectoryNotFoundException(L.T("المجلد غير موجود: ") + target);
                ShellLauncher.Open(target); // opens in Explorer
                break;

            case RunKind.Program:
                var args = Environment.ExpandEnvironmentVariables(run.Arguments ?? "");
                ShellLauncher.Open(target, args, Path.IsPathRooted(target) ? Path.GetDirectoryName(target) : null);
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
                throw new ArgumentException(L.T("نوع غير معروف: ") + run.Kind);
        }
    }

    /// <summary>
    /// A command under another account of this PC (an administrator's), for PCs without the teacher key. The password
    /// is handed to Windows only: never on a command line, never in the log. Windows gives full rights this way to
    /// the built-in Administrator account (or with UAC off); other administrator accounts get normal rights.
    /// </summary>
    public static void RunAs(string command, string user, string password)
    {
        var target = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
        if (target.Length == 0) throw new ArgumentException(L.T("لا يوجد ما يُشغَّل"));
        int slash = user.IndexOf('\\');
        var secret = new System.Security.SecureString();
        foreach (char c in password) secret.AppendChar(c);
        secret.MakeReadOnly();
        Log.Info($"Run as {user}: cmd.exe /c {target}");
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", "/c " + target)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                Domain = slash > 0 ? user.Substring(0, slash) : Environment.MachineName,
                UserName = slash > 0 ? user.Substring(slash + 1) : user,
                Password = secret,
                LoadUserProfile = true,
                // The student's own folder is closed to the other account.
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is 1326 or 1327 or 1331)
        {
            throw new InvalidOperationException(ex.NativeErrorCode == 1326
                ? L.T("اسم حساب المسؤول أو كلمة سره غير صحيحة")
                : L.T("ويندوز رفض هذا الحساب (معطّل أو بلا كلمة سر)"));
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
            _ => throw new ArgumentException(L.T("أمر غير معروف: ") + power.Action),
        };
        Log.Info($"Power: shutdown {args}");
        using var p = Process.Start(new ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true })!;
        if (p.WaitForExit(10000) && p.ExitCode != 0)
            throw new InvalidOperationException(L.T("shutdown.exe خطأ {0}", p.ExitCode));
    }
}
