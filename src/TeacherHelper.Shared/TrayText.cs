using System.Globalization;
using System.Reflection;
using System.Windows.Forms;

namespace TeacherHelper.Shared;

/// <summary>Version and build date shown when hovering the tray icon.</summary>
public static class AppInfo
{
    public static string Version =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "?";

    /// <summary>Date the exe was built (the setup keeps the file time). Invariant: Arabic Windows may use the Hijri calendar.</summary>
    public static string BuildDate
    {
        get
        {
            try { return File.GetLastWriteTime(Assembly.GetEntryAssembly()!.Location).ToString("yyyy/MM/dd", CultureInfo.InvariantCulture); }
            catch { return ""; }
        }
    }

    public static string VersionLine => $"الإصدار {Version} · {BuildDate}";
}

public static class TrayText
{
    /// <summary>
    /// NotifyIcon.Text refuses more than 63 characters on .NET Framework although Windows shows 127:
    /// set the field directly so the status and the version line both fit.
    /// </summary>
    public static void Set(NotifyIcon icon, string text)
    {
        if (text.Length > 127) text = text.Substring(0, 127);
        if (text.Length <= 63)
        {
            icon.Text = text;
            return;
        }
        try
        {
            const BindingFlags f = BindingFlags.NonPublic | BindingFlags.Instance;
            var t = typeof(NotifyIcon);
            t.GetField("text", f)!.SetValue(icon, text);
            if ((bool)t.GetField("added", f)!.GetValue(icon)!)
                t.GetMethod("UpdateIcon", f)!.Invoke(icon, new object[] { true });
        }
        catch
        {
            icon.Text = text.Substring(0, 63);
        }
    }
}
