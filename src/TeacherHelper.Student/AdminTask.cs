using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Administrator actions for students whose Windows account is a standard user: a command, or a setup (the update of
/// this program). The agent has no such rights, so (like <see cref="DeepFreeze"/>) it writes the request to
/// %LocalAppData%\TeacherHelper\admin.json and starts the "TeacherHelper Admin" task, which runs "--admin-task" as
/// SYSTEM.
/// <para>
/// Unlike the other tasks, the request is not signed with the class key (every student program holds that one) but
/// by the teacher's own key: this PC only has its public half, stored by the installer in HKLM where students cannot
/// change it. So only the teacher PC can make a request; one made for another PC or used before is refused.
/// </para>
/// </summary>
static class AdminTask
{
    const string RequestFile = "admin.json";
    const string RootKey = @"SOFTWARE\TeacherHelper"; // HKLM
    const string KeyValue = "AdminKey";
    const string MarkerKey = RootKey + @"\Admin";     // last Seq used on this PC

    /// <summary>On disk: the teacher's request, and where the agent saved the setup it is about.</summary>
    public sealed class Stored
    {
        public string Sid { get; set; } = "";
        public string? File { get; set; }
        public AdminRequest Request { get; set; } = new();
    }

    /// <summary>The teacher's public key on this PC, null when it was installed without one.</summary>
    public static string? InstalledKey()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(RootKey);
            return k?.GetValue(KeyValue) is string s && s.Length > 0 ? s : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>From the installer ("--register-task --admin-key=..."), elevated.</summary>
    public static void InstallKey(string key)
    {
        using var k = Registry.LocalMachine.CreateSubKey(RootKey)!;
        k.SetValue(KeyValue, key);
        Log.Info($"Teacher key {Crypto.KeyId(key)} installed");
    }

    // ---------------------------------------------------------------- agent (signed-in user, not elevated)

    /// <summary>Writes the request and starts the SYSTEM task. Throws on failure (the caller reports it).</summary>
    public static void Send(AdminRequest request, string? file)
    {
        var stored = new Stored { Sid = WindowsIdentity.GetCurrent().User!.Value, File = file, Request = request };
        JsonFile.Save(Path.Combine(AppPaths.LocalDir, RequestFile), stored);
        Log.Info($"Administrator request written ({request.Kind}); starting the SYSTEM task");
        StudentTask.RunSystemTask(StudentTask.AdminName);
    }

    // ---------------------------------------------------------------- "--admin-task" (SYSTEM)

    /// <summary>Runs the new, valid requests of the signed-in users, oldest first.</summary>
    public static int Apply()
    {
        try
        {
            var key = InstalledKey();
            if (key is null)
            {
                Log.Info("Admin: no teacher key on this PC, nothing is run");
                return 0;
            }

            var valid = new List<Stored>();
            foreach (var sid in Registry.Users.GetSubKeyNames().Where(Restrictions.IsUserSid))
            {
                var dir = Restrictions.ProfileDir(sid);
                if (dir is null) continue;
                var path = Path.Combine(dir, "AppData", "Local", "TeacherHelper", RequestFile);
                if (!File.Exists(path)) continue;
                var stored = Json.Deserialize<Stored>(File.ReadAllText(path));
                var req = stored?.Request;
                if (stored is null || req is null || stored.Sid != sid) continue;
                if (!Crypto.Verify(key, req.SignedText(), req.Signature))
                {
                    Log.Info($"Admin: ignoring a request not signed by the teacher ({sid})");
                    continue;
                }
                if (!string.Equals(req.Pc, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Info($"Admin: ignoring a request made for {req.Pc}");
                    continue;
                }
                valid.Add(stored);
            }

            foreach (var stored in valid.OrderBy(s => s.Request.Seq))
            {
                var req = stored.Request;
                if (req.Seq <= LastSeq()) continue; // done already, or an old one put back
                using (var marker = Registry.LocalMachine.CreateSubKey(MarkerKey)!)
                    marker.SetValue("Seq", req.Seq.ToString());
                try
                {
                    if (req.Kind == AdminKind.Setup) RunSetup(stored);
                    else if (req.Kind == AdminKind.Command) RunCommand(req.Command);
                    else Log.Info($"Admin: unknown kind '{req.Kind}'");
                }
                catch (Exception ex)
                {
                    Log.Error($"Admin: request {req.Seq} failed", ex);
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Applying the administrator requests failed", ex);
            return 1;
        }
    }

    static void RunCommand(string command)
    {
        Log.Info("Admin: " + command);
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + command)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        });
        if (p is null) return;
        if (p.WaitForExit(60_000)) Log.Info($"Admin: finished, exit code {p.ExitCode}");
        else Log.Info("Admin: still running after one minute");
    }

    /// <summary>
    /// The setup was saved by the agent in the student's own folder, where the student can change it: it is copied
    /// next to this program (administrators only) and checked there against the hash the teacher signed.
    /// </summary>
    static void RunSetup(Stored stored)
    {
        var source = stored.File ?? "";
        if (!File.Exists(source)) throw new FileNotFoundException("The setup is not there", source);
        var dir = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!, "upgrade");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir))
        {
            try { File.Delete(old); }
            catch { } // a setup still running
        }
        var setup = Path.Combine(dir, $"setup-{stored.Request.Seq}.exe");
        File.Copy(source, setup, overwrite: true);
        if (!Crypto.SameText(Crypto.FileSha256(setup), (stored.Request.Sha256 ?? "").ToUpperInvariant()))
        {
            File.Delete(setup);
            throw new InvalidDataException("The setup is not the file the teacher sent");
        }
        var arguments = Environment.ExpandEnvironmentVariables(stored.Request.Command ?? "");
        Process.Start(new ProcessStartInfo(setup, arguments) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        Log.Info($"Admin: started {setup} {arguments}");
    }

    static long LastSeq()
    {
        using var k = Registry.LocalMachine.OpenSubKey(MarkerKey);
        return k?.GetValue("Seq") is string s && long.TryParse(s, out long seq) ? seq : 0;
    }
}
