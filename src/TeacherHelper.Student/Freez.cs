using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// "تجميد قاعتي" (Freez, H:\ai-projects\freez): our own freeze driver, driven through its command line freez.exe.
/// <para>
/// Status: freez.exe publishes it in HKLM\SOFTWARE\Freez (readable by every user) at each start and after each change.
/// </para>
/// <para>
/// Requests (freeze, thaw, thaw once, panel password, uninstall) take the same road as <see cref="DeepFreeze"/>: the
/// agent (not elevated) writes %LocalAppData%\TeacherHelper\freez.json, signed with the class key, and starts the
/// "TeacherHelper DeepFreeze" SYSTEM task. That task runs a request only when the teacher's key signed it for this
/// PC, or when it comes from an administrator account (which could do the same by itself). freez.exe then changes the
/// mode without the panel password ("--as-system", SYSTEM only), and the PC restarts.
/// </para>
/// </summary>
static class Freez
{
    const string RequestFile = "freez.json";
    const string StateKey = @"SOFTWARE\Freez";
    const string MarkerKey = @"SOFTWARE\TeacherHelper\Freez"; // HKLM: last applied Seq and the answer (Note)

    // ---------------------------------------------------------------- status (any user)

    public sealed class Status
    {
        public string? State, Next, Setup, SetupMessage, Note;
    }

    /// <summary>null when "تجميد قاعتي" was never installed on this PC.</summary>
    public static Status? Read()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey(StateKey);
            if (k is null) return null;
            using var note = hklm.OpenSubKey(MarkerKey);
            return new Status
            {
                State = k.GetValue("Status") as string,
                Next = k.GetValue("NextBoot") as string,
                Setup = k.GetValue("Setup") as string,
                SetupMessage = k.GetValue("SetupMessage") as string,
                Note = note?.GetValue("Note") as string,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>"frozen" / "thawed" for the teacher's badge, null when the driver is not protecting C: (yet).</summary>
    public static string? Badge(Status? s) => s?.State switch
    {
        "frozen" => "frozen",
        "thawed" or "safe-mode" => "thawed",
        _ => null,
    };

    // ---------------------------------------------------------------- agent (signed-in user, not elevated)

    public sealed class StoredRequest
    {
        public string Sid { get; set; } = "";
        public string Action { get; set; } = "";
        public int Boots { get; set; }
        public bool Restart { get; set; }

        /// <summary>The panel password, AES-encrypted with the class key.</summary>
        public string Password { get; set; } = "";
        public long Seq { get; set; }
        public AdminRequest? Request { get; set; }
        public string Mac { get; set; } = "";

        public string Signed => $"freez|{Sid}|{Action}|{Boots}|{Restart}|{Password}|{Seq}|{Request?.Signature}";
    }

    public static void Send(FreezPayload p, byte[] classKey)
    {
        var req = new StoredRequest
        {
            Sid = WindowsIdentity.GetCurrent().User!.Value,
            Action = p.Action,
            Boots = p.Boots,
            Restart = p.Restart,
            Password = Crypto.Encrypt(classKey, p.Password ?? ""),
            Seq = Math.Max(DateTime.UtcNow.Ticks, LastSeq() + 1),
            Request = p.Request,
        };
        req.Mac = Crypto.HmacBase64(classKey, req.Signed);
        JsonFile.Save(Path.Combine(AppPaths.LocalDir, RequestFile), req);
        Log.Info($"Freez request written ({p.Action}); starting the SYSTEM task");
        StudentTask.RunDeepFreezeTask();
    }

    // ---------------------------------------------------------------- "--deep-freeze" (SYSTEM)

    /// <summary>Runs the newest valid request of the signed-in users.</summary>
    public static int Apply()
    {
        try
        {
            var classKey = Crypto.DeriveClassKey(ClassFile.Load().ClassPassword);
            var teacherKey = AdminTask.InstalledKey();
            long last = LastSeq();
            StoredRequest? best = null;

            foreach (var sid in Registry.Users.GetSubKeyNames().Where(Restrictions.IsUserSid))
            {
                var dir = Restrictions.ProfileDir(sid);
                if (dir is null) continue;
                var path = Path.Combine(dir, "AppData", "Local", "TeacherHelper", RequestFile);
                if (!File.Exists(path)) continue;
                var req = Json.Deserialize<StoredRequest>(File.ReadAllText(path));
                if (req is null || req.Sid != sid || req.Seq <= last) continue;
                if (!Crypto.SameText(req.Mac, Crypto.HmacBase64(classKey, req.Signed)))
                {
                    Log.Info($"Freez: ignoring an unsigned request ({sid})");
                    continue;
                }
                if (!Allowed(req, classKey, teacherKey, sid)) continue;
                if (best is null || req.Seq > best.Seq) best = req;
            }
            if (best is null) return 0;

            // First: a restart must not run the same request again.
            using (var marker = Registry.LocalMachine.CreateSubKey(MarkerKey)!)
                marker.SetValue("Seq", best.Seq.ToString());

            var password = best.Action == FreezAction.Password ? Crypto.Decrypt(classKey, best.Password) ?? "" : null;
            bool ok = Run(best.Action, best.Boots, password, out string text);
            SetNote(best.Seq, ok, text);
            Log.Info($"Freez: {best.Action} -> {(ok ? "ok" : "failed")}: {text}");
            if (ok && best.Restart)
                Process.Start(new ProcessStartInfo(SystemTool("shutdown.exe"), "/r /f /t 5") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Log.Error("Applying the Freez request failed", ex);
            return 1;
        }
    }

    /// <summary>Signed by the teacher's key for this PC and this very request, or written by an administrator.</summary>
    static bool Allowed(StoredRequest req, byte[] classKey, string? teacherKey, string sid)
    {
        var r = req.Request;
        if (teacherKey is not null && r is not null && r.Kind == AdminKind.Freez
            && string.Equals(r.Pc, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            && Crypto.Verify(teacherKey, r.SignedText(), r.Signature))
        {
            var password = req.Action == FreezAction.Password ? Crypto.Decrypt(classKey, req.Password) ?? "" : "";
            var expected = FreezPayload.SignedCommand(req.Action, req.Boots, req.Restart,
                FreezPayload.PasswordTag(classKey, req.Action, password));
            if (r.Command == expected) return true;
            Log.Info("Freez: the teacher's signature is for another request");
            return false;
        }
        if (IsLocalAdministrator(sid)) return true;
        Log.Info($"Freez: refused, not signed by the teacher's key and {sid} is not an administrator");
        return false;
    }

    static bool Run(string action, int boots, string? password, out string text)
    {
        var exe = FreezExe();
        if (exe is null)
        {
            text = L.T("تجميد قاعتي غير مثبّت على هذا الحاسوب");
            return false;
        }
        var drive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\');
        string args = action switch
        {
            FreezAction.Freeze => $"freeze {drive} --as-system",
            FreezAction.Thaw => $"thaw {drive} --as-system",
            FreezAction.ThawOnce => $"thaw-once {drive} --boots {Math.Max(1, Math.Min(100, boots))} --as-system",
            FreezAction.Password => "password reset --as-system",
            FreezAction.Uninstall => "uninstall",
            _ => "",
        };
        if (args.Length == 0)
        {
            text = L.T("طلب غير معروف: ") + action;
            return false;
        }
        var psi = new ProcessStartInfo(exe, args + " --lang ar")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, // freez.exe writes UTF-8 when redirected
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (password is not null) psi.EnvironmentVariables["FREEZ_PASSWORD"] = password; // never on the command line
        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync();
        var stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit(120_000);
        var error = stderr.Result.Trim();
        if (error.StartsWith("error: ", StringComparison.Ordinal)) error = error.Substring(7);
        bool ok = p.HasExited && p.ExitCode == 0;
        text = ok ? action switch
        {
            FreezAction.Freeze => L.T("مجمّد ابتداءً من إعادة التشغيل القادمة"),
            FreezAction.Thaw => L.T("غير مجمّد ابتداءً من إعادة التشغيل القادمة"),
            FreezAction.ThawOnce => L.T("بدون تجميد لـ {0} إعادة تشغيل، ثم يعود التجميد", Math.Max(1, boots)),
            FreezAction.Password => L.T("تم حفظ كلمة سر اللوحة (تُطبَّق بعد إعادة التشغيل)"),
            FreezAction.Uninstall => L.T("تمت إزالة تجميد قاعتي (تكتمل بعد إعادة التشغيل)"),
            _ => stdout.Trim(),
        } : (error.Length > 0 ? error : stdout.Trim());
        return ok;
    }

    /// <summary>HKLM\SOFTWARE\Freez "Path" (written by freez.exe itself), else the default folder.</summary>
    static string? FreezExe()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey(StateKey);
            if (k?.GetValue("Path") is string path && File.Exists(path)) return path;
        }
        catch
        {
            // the default below
        }
        var pf = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var exe = Path.Combine(pf, "Freez", "freez.exe");
        return File.Exists(exe) ? exe : null;
    }

    static string SystemTool(string name) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32", name);

    static void SetNote(long seq, bool ok, string text)
    {
        using var k = Registry.LocalMachine.CreateSubKey(MarkerKey)!;
        k.SetValue("Note", $"{seq}|{(ok ? 1 : 0)}|{text}");
    }

    static long LastSeq()
    {
        using var k = Registry.LocalMachine.OpenSubKey(MarkerKey);
        return k?.GetValue("Seq") is string s && long.TryParse(s, out long seq) ? seq : 0;
    }

    // ---------------------------------------------------------------- local Administrators group

    [StructLayout(LayoutKind.Sequential)]
    struct LocalGroupMembersInfo0
    {
        public IntPtr Sid;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetLocalGroupGetMembers(string? server, string group, int level, out IntPtr buffer, int max,
                                              out int read, out int total, IntPtr resume);

    [DllImport("netapi32.dll")]
    static extern int NetApiBufferFree(IntPtr buffer);

    /// <summary>Direct member of the local Administrators group (looked up by SID: its name depends on the language).</summary>
    static bool IsLocalAdministrator(string sid)
    {
        try
        {
            var group = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Translate(typeof(NTAccount)).Value;
            int slash = group.IndexOf('\\');
            if (slash >= 0) group = group.Substring(slash + 1);
            if (NetLocalGroupGetMembers(null, group, 0, out var buffer, -1, out int read, out _, IntPtr.Zero) != 0) return false;
            try
            {
                int size = Marshal.SizeOf(typeof(LocalGroupMembersInfo0));
                for (int i = 0; i < read; i++)
                {
                    var info = (LocalGroupMembersInfo0)Marshal.PtrToStructure(new IntPtr(buffer.ToInt64() + i * size), typeof(LocalGroupMembersInfo0))!;
                    if (new SecurityIdentifier(info.Sid).Value == sid) return true;
                }
            }
            finally
            {
                NetApiBufferFree(buffer);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Reading the Administrators group failed", ex);
        }
        return false;
    }
}
