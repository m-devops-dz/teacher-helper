using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Windows' compatibility setting "Run this program as an administrator" (RUNASADMIN) on the agent breaks it for
/// students: on a standard account Windows asks for an administrator password at every start (given, the agent then
/// runs as that administrator, so a multiseat seat looks like another user), and it silently skips the agent at
/// sign-in. The agent never needs it (the task already gives administrators full rights), so it is removed, for this
/// program only, in the machine and every signed-in account. Needs administrator rights (installer, admin agent).
/// </summary>
static class RunAsAdminFlag
{
    const string LayersKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    const string Flag = "RUNASADMIN";

    /// <summary>Returns how many settings were changed.</summary>
    public static int Clear(string exePath)
    {
        int changed = 0;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                changed += ClearIn(hklm, exePath, "machine");
            }
            catch (Exception ex)
            {
                Log.Info($"Compatibility flags (machine): {ex.Message}");
            }
        }
        // Signed-in accounts only (their hives are loaded); "_Classes" hives have no such key.
        foreach (var sid in Registry.Users.GetSubKeyNames().Where(n => n.StartsWith("S-1-5-21-") && !n.EndsWith("_Classes")))
        {
            try
            {
                using var user = Registry.Users.OpenSubKey(sid);
                if (user is not null) changed += ClearIn(user, exePath, sid);
            }
            catch (Exception ex)
            {
                Log.Info($"Compatibility flags ({sid}): {ex.Message}");
            }
        }
        return changed;
    }

    static int ClearIn(RegistryKey root, string exePath, string where)
    {
        using var layers = root.OpenSubKey(LayersKey, writable: true);
        if (layers is null) return 0;
        int changed = 0;
        foreach (var name in layers.GetValueNames())
        {
            if (!string.Equals(name, exePath, StringComparison.OrdinalIgnoreCase)) continue;
            var tokens = (layers.GetValue(name) as string ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (tokens.RemoveAll(t => t.Equals(Flag, StringComparison.OrdinalIgnoreCase)) == 0) continue;
            // What is left: other settings the user chose, or only the "~" / "$" markers.
            if (tokens.All(t => t is "~" or "$")) layers.DeleteValue(name, throwOnMissingValue: false);
            else layers.SetValue(name, string.Join(" ", tokens));
            Log.Info($"Removed \"run as administrator\" from the agent ({where})");
            changed++;
        }
        return changed;
    }
}
