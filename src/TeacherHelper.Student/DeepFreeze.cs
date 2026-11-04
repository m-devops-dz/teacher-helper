using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Thaw / freeze Deep Freeze Standard and restart. Deep Freeze shows its password window at SYSTEM integrity on
/// purpose, so a normal user - even an elevated one - cannot type into it; only SYSTEM can. The agent is not
/// elevated, so (exactly like <see cref="Restrictions"/>) it writes a request signed with the class key to
/// %LocalAppData%\TeacherHelper\deepfreeze.json and starts the "TeacherHelper DeepFreeze" task, which runs
/// "--deep-freeze" as SYSTEM: that checks the signature, then drives Deep Freeze with the bundled dfctl.exe.
/// <para>
/// The Deep Freeze password is encrypted with the class key in the request (so it is not sitting in the file in
/// the clear) and handed to dfctl.exe in an environment variable, never on a command line a student could read.
/// Its secrecy still rests on the class password, like everything else the two sides share.
/// </para>
/// </summary>
static class DeepFreeze
{
    const string RequestFile = "deepfreeze.json";
    const string MarkerKey = @"SOFTWARE\TeacherHelper\DeepFreeze"; // HKLM: last applied Seq (Deep Freeze is per-PC)

    public sealed class Request
    {
        public string Sid { get; set; } = "";
        public bool Frozen { get; set; }

        /// <summary>The Deep Freeze password, AES-encrypted with the class key.</summary>
        public string Password { get; set; } = "";

        /// <summary>Only increases: an old request copied back over the file is ignored.</summary>
        public long Seq { get; set; }

        public string Signed => $"deepfreeze|{Sid}|{Frozen}|{Password}|{Seq}";
    }

    /// <summary>
    /// Current Deep Freeze boot state to show the teacher: "frozen", "thawed", or null when Deep Freeze is not
    /// installed. Any user can read it. Deep Freeze Standard is 32-bit, so on 64-bit Windows the key is under
    /// Wow6432Node: look in both registry views.
    /// </summary>
    public static string? ReadStatus()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var k = baseKey.OpenSubKey(@"SOFTWARE\Faronics\Deep Freeze 6");
                if (k?.GetValue("DF Status") is string s && s.Length > 0)
                    return s.Equals("Frozen", StringComparison.OrdinalIgnoreCase) ? "frozen" : "thawed";
            }
            catch
            {
                // try the other view
            }
        }
        return null;
    }

    // ---------------------------------------------------------------- agent (signed-in user, not elevated)

    /// <summary>Writes the signed request and starts the SYSTEM task. Throws on failure (the caller reports it).</summary>
    public static void Send(DeepFreezePayload p, byte[] classKey)
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        var req = new Request
        {
            Sid = sid,
            Frozen = p.Frozen,
            Password = Crypto.Encrypt(classKey, p.Password ?? ""),
            Seq = Math.Max(DateTime.UtcNow.Ticks, LastSeq() + 1), // a PC clock set back must not block requests
        };
        var signed = Crypto.HmacBase64(classKey, req.Signed);
        var stored = new StoredRequest { Sid = req.Sid, Frozen = req.Frozen, Password = req.Password, Seq = req.Seq, Mac = signed };
        JsonFile.Save(Path.Combine(AppPaths.LocalDir, RequestFile), stored);
        Log.Info($"Deep Freeze request written ({(p.Frozen ? "freeze" : "thaw")}); starting the SYSTEM task");
        StudentTask.RunDeepFreezeTask();
    }

    /// <summary>On disk: the request plus its signature.</summary>
    public sealed class StoredRequest
    {
        public string Sid { get; set; } = "";
        public bool Frozen { get; set; }
        public string Password { get; set; } = "";
        public long Seq { get; set; }
        public string Mac { get; set; } = "";
    }

    // ---------------------------------------------------------------- "--deep-freeze" (SYSTEM)

    /// <summary>Applies the newest valid request of any signed-in user: drives Deep Freeze and restarts.</summary>
    public static int Apply()
    {
        try
        {
            var key = Crypto.DeriveClassKey(ClassFile.Load().ClassPassword);
            long last = LastSeq();
            StoredRequest? best = null;

            foreach (var sid in Registry.Users.GetSubKeyNames().Where(Restrictions.IsUserSid))
            {
                var dir = Restrictions.ProfileDir(sid);
                if (dir is null) continue;
                var path = Path.Combine(dir, "AppData", "Local", "TeacherHelper", RequestFile);
                if (!File.Exists(path)) continue;
                var req = Json.Deserialize<StoredRequest>(File.ReadAllText(path));
                if (req is null || req.Sid != sid) continue;
                var expect = Crypto.HmacBase64(key, new Request { Sid = req.Sid, Frozen = req.Frozen, Password = req.Password, Seq = req.Seq }.Signed);
                if (!Crypto.SameText(req.Mac, expect))
                {
                    Log.Info($"Deep Freeze: ignoring an unsigned request for {sid}");
                    continue;
                }
                if (req.Seq <= last) continue;
                if (best is null || req.Seq > best.Seq) best = req;
            }

            if (best is null) return 0; // nothing new to do
            var password = Crypto.Decrypt(key, best.Password);
            if (password is null) { Log.Error("Deep Freeze: could not decrypt the password", null); return 1; }

            // Record the sequence first: dfctl restarts the PC, so we must not be able to run this request again.
            using (var marker = Registry.LocalMachine.CreateSubKey(MarkerKey)!)
                marker.SetValue("Seq", best.Seq.ToString());

            RunDfctl(best.Frozen, password);
            Log.Info($"Deep Freeze: {(best.Frozen ? "freeze" : "thaw")} requested; dfctl started");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Applying the Deep Freeze request failed", ex);
            return 1;
        }
    }

    /// <summary>Starts the bundled dfctl.exe (as SYSTEM), password in the environment, never on the command line.</summary>
    static void RunDfctl(bool frozen, string password)
    {
        var exe = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!, "dfctl.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("dfctl.exe is missing next to the agent", exe);
        var psi = new ProcessStartInfo(exe, (frozen ? "1" : "0") + " -env")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.EnvironmentVariables["DFCTL_PW"] = password;
        Process.Start(psi)?.Dispose(); // dfctl moves itself onto the user's desktop and restarts the PC
    }

    static long LastSeq()
    {
        using var k = Registry.LocalMachine.OpenSubKey(MarkerKey);
        return k?.GetValue("Seq") is string s && long.TryParse(s, out long seq) ? seq : 0;
    }
}
