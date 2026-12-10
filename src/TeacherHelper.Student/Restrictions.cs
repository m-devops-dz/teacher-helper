using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Per-user Windows policies the teacher can turn on (see <see cref="RestrictionsPayload"/>).
/// <para>
/// A user can only read HKCU\...\Policies, and the agent is not elevated, so it cannot write them itself. It writes a
/// request signed with the class key to %LocalAppData%\TeacherHelper\policy.json and starts the "TeacherHelper
/// Policies" task, which runs "--apply-policies" as SYSTEM: that checks the signature (a student who edits or replays
/// the file changes nothing) and writes the policies into each signed-in user's hive.
/// </para>
/// A value is only ever removed if this program wrote it (markers in HKLM, out of the students' reach): a policy
/// the school administrator set stays in place.
/// </summary>
static class Restrictions
{
    const string SystemKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    const string MarkersKey = @"SOFTWARE\TeacherHelper\Policies"; // HKLM, one subkey per user SID
    const string OldOwnKey = @"Software\TeacherHelper", OldMarker = "TaskMgrDisabledByUs"; // version 1.2, HKCU
    const string RequestFile = "policy.json";

    sealed class Policy
    {
        public Policy(string key, string name)
        {
            Key = key;
            Name = name;
        }

        public string Key { get; }
        public string Name { get; }
    }

    static readonly Policy TaskManager = new(SystemKey, "DisableTaskMgr");

    /// <summary>
    /// No "Change a password" and no "Sign out" on the Ctrl+Alt+Del screen. "Lock", "Restart" and "Shut down" stay:
    /// the students need them at the end of the lesson.
    /// </summary>
    static readonly Policy[] CtrlAltDel =
    {
        new(SystemKey, "DisableChangePassword"),
        new(ExplorerKey, "NoLogoff"),
    };

    /// <summary>
    /// Set with the others up to version 1.2.7: they also removed "Lock" (and Win+L) and the power button, from the
    /// Ctrl+Alt+Del screen and from the Start menu. Now only removed where this program set them.
    /// </summary>
    static readonly Policy[] FormerCtrlAltDel =
    {
        new(SystemKey, "DisableLockWorkstation"),
        new(ExplorerKey, "NoClose"),
    };

    /// <summary>No network icon in the notification area, so the student cannot pick another Wi-Fi from there.</summary>
    static readonly Policy NetworkIcon = new(ExplorerKey, "HideSCANetwork");

    /// <summary>
    /// Set by version 1.2.2-1.2.3 for Windows 11, which ignores HideSCANetwork. It hides nothing there either (tested on
    /// 23H2), so it is now only removed where this program set it.
    /// </summary>
    static readonly Policy QuickSettings = new(@"Software\Policies\Microsoft\Windows\Explorer", "DisableControlCenter");

    static IEnumerable<Policy> All => CtrlAltDel.Concat(FormerCtrlAltDel).Concat(new[] { TaskManager, NetworkIcon, QuickSettings });

    public sealed class Request
    {
        public string Sid { get; set; } = "";
        public bool BlockCtrlAltDel { get; set; }
        public bool DisableTaskManager { get; set; }
        public bool HideNetworkIcon { get; set; }

        /// <summary>Airplane mode blocked (machine-wide, see <see cref="AirplaneMode"/>).</summary>
        public bool BlockAirplaneMode { get; set; }

        /// <summary>Only increases: an old request copied back over the file is ignored.</summary>
        public long Seq { get; set; }
        public string Mac { get; set; } = "";

        public string Signed => $"restrictions|{Sid}|{BlockCtrlAltDel}|{DisableTaskManager}|{HideNetworkIcon}|{BlockAirplaneMode}|{Seq}";
    }

    // ---------------------------------------------------------------- agent (signed-in user, not elevated)

    static string? _requested;

    /// <summary>Network icon setting the taskbar was started with (Explorer only reads it when it starts).</summary>
    static bool? _shellHidesIcon;

    /// <summary><paramref name="locked"/>: Task Manager is also disabled while the lock screen is shown.</summary>
    /// <paramref name="exiting"/>: the agent is closing, so the task is started now (a background task would die with it).
    public static void Apply(RestrictionsPayload r, bool locked, byte[] classKey, bool exiting = false)
    {
        bool taskManager = r.DisableTaskManager || locked;
        bool airplane = r.BlockAirplaneMode && r.AllowedSsids is { Count: > 0 };
        var wanted = $"{r.BlockCtrlAltDel}/{taskManager}/{r.HideNetworkIcon}/{airplane}";
        if (wanted == _requested) return;
        _requested = wanted;
        // The first request is the saved state, already in effect since logon; a later change needs a new taskbar.
        bool restartShell = _shellHidesIcon is bool shown && shown != r.HideNetworkIcon && !IsWindows11;
        _shellHidesIcon = r.HideNetworkIcon;
        try
        {
            var sid = WindowsIdentity.GetCurrent().User!.Value;
            var req = new Request { Sid = sid, BlockCtrlAltDel = r.BlockCtrlAltDel, DisableTaskManager = taskManager, HideNetworkIcon = r.HideNetworkIcon, BlockAirplaneMode = airplane };
            req.Seq = Math.Max(DateTime.UtcNow.Ticks, LastSeq(sid) + 1); // a PC clock set back must not block requests
            req.Mac = Crypto.HmacBase64(classKey, req.Signed);
            JsonFile.Save(Path.Combine(AppPaths.LocalDir, RequestFile), req);
        }
        catch (Exception ex)
        {
            Log.Error("Requesting restrictions failed", ex);
            return;
        }

        if (exiting)
        {
            try { StudentTask.RunPolicyTask(); }
            catch (Exception ex) { Log.Error("Starting the policy task failed", ex); }
            return;
        }

        Task.Run(async () =>
        {
            try { StudentTask.RunPolicyTask(); }
            catch (Exception ex) { Log.Error("Starting the policy task failed", ex); return; }

            // Explorer re-reads its policies (Start menu power and sign-out entries) without signing out. SYSTEM
            // runs in another session, so the broadcast is sent from here once the task had time to finish.
            await Task.Delay(3000);
            NotifyPolicyChange();
            if (restartShell) RestartShell();
        });
    }

    /// <summary>
    /// Windows 11 keeps its network icon whatever the policies say (part of the Quick Settings button): restarting its
    /// taskbar would change nothing, and on 23H2 the restarted Explorer failed ("not enough memory", taskbar gone).
    /// </summary>
    public static bool IsWindows11 => Environment.OSVersion.Version is { Major: 10, Build: >= 22000 };

    static long LastSeq(string sid)
    {
        using var k = Registry.LocalMachine.OpenSubKey(MarkersKey + "\\" + sid);
        return k?.GetValue("Seq") is string s && long.TryParse(s, out long seq) ? seq : 0;
    }

    /// <summary>
    /// Restarts the taskbar so it shows / hides the network icon now rather than at the next sign-in (Windows 7–10).
    /// Explorer is ended and Windows starts it again by itself (AutoRestartShell), as the normal user: started by this
    /// agent it would run as administrator, and from Task Scheduler it failed ("not enough memory"). Open folder
    /// windows close; programs and files are not touched.
    /// </summary>
    static void RestartShell()
    {
        try
        {
            int session = Process.GetCurrentProcess().SessionId;
            foreach (var p in ShellProcesses(session))
            {
                try { p.Kill(); } catch { }
            }
            Log.Info("Taskbar ended to apply the network icon setting: Windows starts it again");
        }
        catch (Exception ex)
        {
            Log.Error("Restarting the taskbar failed", ex);
        }
    }

    static List<Process> ShellProcesses(int session) =>
        Process.GetProcessesByName("explorer").Where(p => p.SessionId == session).ToList();

    static void NotifyPolicyChange() =>
        SendMessageTimeout(new IntPtr(0xFFFF), 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, "Policy", 2 /* SMTO_ABORTIFHUNG */, 1000, out _);

    // ---------------------------------------------------------------- "--apply-policies" (SYSTEM)

    /// <summary>Applies the latest valid request of every signed-in user.</summary>
    public static int ApplyRequests()
    {
        var key = Crypto.DeriveClassKey(ClassFile.Load().ClassPassword);
        bool? airplane = null; // machine-wide: blocked while any signed-in student's teacher asks for it
        foreach (var sid in Registry.Users.GetSubKeyNames().Where(IsUserSid))
        {
            try
            {
                var dir = ProfileDir(sid);
                if (dir is null) continue;
                var path = Path.Combine(dir, "AppData", "Local", "TeacherHelper", RequestFile);
                if (!File.Exists(path)) continue;
                var req = Json.Deserialize<Request>(File.ReadAllText(path));
                if (req is null || req.Sid != sid || !Crypto.SameText(req.Mac, Crypto.HmacBase64(key, req.Signed)))
                {
                    Log.Info($"Policies: ignoring an unsigned request for {sid}");
                    continue;
                }
                airplane = airplane == true || req.BlockAirplaneMode;
                if (req.Seq <= LastSeq(sid)) continue;

                using var hive = Registry.Users.OpenSubKey(sid, writable: true);
                if (hive is null) continue;
                using var markers = Registry.LocalMachine.CreateSubKey(MarkersKey + "\\" + sid)!;
                MigrateOldMarker(hive, markers);
                Set(hive, markers, TaskManager, req.DisableTaskManager);
                foreach (var v in CtrlAltDel) Set(hive, markers, v, req.BlockCtrlAltDel);
                foreach (var v in FormerCtrlAltDel) Set(hive, markers, v, false);
                Set(hive, markers, NetworkIcon, req.HideNetworkIcon);
                Set(hive, markers, QuickSettings, false);
                markers.SetValue("Seq", req.Seq.ToString());
                Log.Info($"Policies for {sid}: Ctrl+Alt+Del blocked {req.BlockCtrlAltDel}, Task Manager disabled {req.DisableTaskManager}, network icon hidden {req.HideNetworkIcon}");
            }
            catch (Exception ex)
            {
                Log.Error($"Applying policies for {sid} failed", ex);
            }
        }
        if (airplane is bool block) AirplaneMode.Apply(block); // no valid request at all: leave it as it is
        return 0;
    }

    static void Set(RegistryKey hive, RegistryKey markers, Policy v, bool on)
    {
        if (on)
        {
            using var policy = hive.CreateSubKey(v.Key)!;
            if (policy.GetValue(v.Name) is not null) return; // already set, maybe by the administrator
            policy.SetValue(v.Name, 1, RegistryValueKind.DWord);
            markers.SetValue(v.Name, 1, RegistryValueKind.DWord);
            return;
        }

        if (markers.GetValue(v.Name) is not 1) return;
        using (var policy = hive.OpenSubKey(v.Key, writable: true))
            policy?.DeleteValue(v.Name, throwOnMissingValue: false);
        markers.DeleteValue(v.Name, throwOnMissingValue: false);
    }

    /// <summary>Version 1.2 wrote DisableTaskMgr itself on PCs where it could (UAC off) and marked it in HKCU.</summary>
    static void MigrateOldMarker(RegistryKey hive, RegistryKey markers)
    {
        using var own = hive.OpenSubKey(OldOwnKey, writable: true);
        if (own?.GetValue(OldMarker) is not 1) return;
        markers.SetValue(TaskManager.Name, 1, RegistryValueKind.DWord);
        own.DeleteValue(OldMarker, throwOnMissingValue: false);
    }

    // ---------------------------------------------------------------- "--clear-restrictions" (uninstall, elevated)

    /// <summary>Removes what we set for every account on the PC, signed in or not.</summary>
    public static int ClearAllUsers()
    {
        var loaded = Registry.Users.GetSubKeyNames();
        using (var profiles = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
        {
            foreach (var sid in profiles?.GetSubKeyNames().Where(IsUserSid) ?? Enumerable.Empty<string>())
            {
                if (loaded.Contains(sid, StringComparer.OrdinalIgnoreCase))
                {
                    using var hive = Registry.Users.OpenSubKey(sid, writable: true);
                    if (hive is not null) Clear(hive, sid);
                    continue;
                }
                var dir = ProfileDir(sid);
                var hivePath = dir is null ? null : Path.Combine(dir, "NTUSER.DAT");
                if (hivePath is not null && File.Exists(hivePath)) ClearOffline(sid, hivePath);
            }
        }
        AirplaneMode.Apply(false);
        try { PowerKeeper.Restore(); }
        catch (Exception ex) { Log.Error("Power settings could not be put back", ex); }
        Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\TeacherHelper", throwOnMissingSubKey: false);
        return 0;
    }

    static void Clear(RegistryKey hive, string sid)
    {
        try
        {
            using var markers = Registry.LocalMachine.CreateSubKey(MarkersKey + "\\" + sid)!;
            MigrateOldMarker(hive, markers);
            foreach (var v in All) Set(hive, markers, v, false);
        }
        catch (Exception ex)
        {
            Log.Error($"Clearing restrictions for {sid} failed", ex);
        }
    }

    internal static bool IsUserSid(string name) => name.StartsWith("S-1-5-21-") && !name.EndsWith("_Classes");

    internal static string? ProfileDir(string sid)
    {
        using var profile = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
        return profile?.GetValue("ProfileImagePath") is string dir ? Environment.ExpandEnvironmentVariables(dir) : null;
    }

    const string TempHive = "TeacherHelperCleanup";

    /// <summary>Accounts not signed in: their hive is loaded for a moment (needs the backup / restore privileges).</summary>
    static void ClearOffline(string sid, string hivePath)
    {
        try
        {
            EnablePrivilege("SeBackupPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            int err = RegLoadKey(HKEY_USERS, TempHive, hivePath);
            if (err != 0) throw new Win32Exception(err);
            try
            {
                using var hive = Registry.Users.OpenSubKey(TempHive, writable: true);
                if (hive is not null) Clear(hive, sid);
            }
            finally
            {
                RegUnLoadKey(HKEY_USERS, TempHive);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Clearing restrictions for {sid} ({hivePath}) failed", ex);
        }
    }

    static void EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x0020 /* TOKEN_ADJUST_PRIVILEGES */, out var token))
            throw new Win32Exception();
        try
        {
            var tp = new TokenPrivileges { Count = 1, Attributes = 2 /* SE_PRIVILEGE_ENABLED */ };
            if (!LookupPrivilegeValue(null, name, out tp.Luid)) throw new Win32Exception();
            if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();
        }
        finally
        {
            CloseHandle(token);
        }
    }

    static readonly UIntPtr HKEY_USERS = new(0x80000003u);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct TokenPrivileges
    {
        public int Count;
        public long Luid;
        public int Attributes;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegLoadKey(UIntPtr hKey, string subKey, string file);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegUnLoadKey(UIntPtr hKey, string subKey);

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, int length, IntPtr previous, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
}
