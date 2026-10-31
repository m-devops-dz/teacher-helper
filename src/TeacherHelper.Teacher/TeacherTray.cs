using System.Drawing;
using System.Reflection;
using TeacherHelper.Shared;
using WinForms = System.Windows.Forms;

namespace TeacherHelper.Teacher;

/// <summary>
/// Notification-area icon: closing the dashboard only hides it here, the class stays connected.
/// </summary>
sealed class TeacherTray : IDisposable
{
    readonly WinForms.NotifyIcon _icon;
    bool _hintShown;

    public TeacherTray()
    {
        var menu = new WinForms.ContextMenuStrip { RightToLeft = WinForms.RightToLeft.Yes };
        var open = new WinForms.ToolStripMenuItem("فتح لوحة التحكم", null, (_, _) => OpenRequested?.Invoke());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        menu.Items.Add("إعادة تشغيل البرنامج", null, (_, _) => RestartRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("خروج", null, (_, _) => ExitRequested?.Invoke());

        Icon? icon = null;
        try { icon = Icon.ExtractAssociatedIcon(Assembly.GetEntryAssembly()!.Location); } catch { }
        _icon = new WinForms.NotifyIcon
        {
            Icon = icon ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke();
        _icon.BalloonTipClicked += (_, _) => OpenRequested?.Invoke();
        SetStatus("");
    }

    public event Action? OpenRequested;
    public event Action? RestartRequested;
    public event Action? ExitRequested;

    public void SetStatus(string text) =>
        TrayText.Set(_icon, "مساعد الأستاذ" + (text.Length > 0 ? " — " + text : "") + "\n" + AppInfo.VersionLine);

    /// <summary>Once per run, the first time the dashboard is closed.</summary>
    public void ShowHiddenHint()
    {
        if (_hintShown) return;
        _hintShown = true;
        try
        {
            _icon.ShowBalloonTip(4000, "مساعد الأستاذ",
                "البرنامج ما زال يعمل هنا والحواسيب متصلة. للخروج: زر أيمن على الأيقونة ← خروج.", WinForms.ToolTipIcon.Info);
        }
        catch { }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
