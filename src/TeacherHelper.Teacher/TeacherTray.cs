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
    Action? _balloonAction;

    public TeacherTray()
    {
        var menu = new WinForms.ContextMenuStrip { RightToLeft = WinForms.RightToLeft.Yes };
        var open = new WinForms.ToolStripMenuItem("فتح لوحة التحكم", null, (_, _) => OpenRequested?.Invoke());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        var share = new WinForms.ToolStripMenuItem("مشاركة شاشتي مع التلاميذ", null, (_, _) => ShareToggled?.Invoke());
        menu.Items.Add(share);
        menu.Opening += (_, _) => share.Text = IsSharing?.Invoke() == true ? "إيقاف مشاركة الشاشة" : "مشاركة شاشتي مع التلاميذ";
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
        _icon.BalloonTipClicked += (_, _) =>
        {
            var act = _balloonAction;
            _balloonAction = null;
            if (act is not null) act();
            else OpenRequested?.Invoke();
        };
        SetStatus("");
    }

    public event Action? OpenRequested;
    public event Action? RestartRequested;
    public event Action? ShareToggled;
    public Func<bool>? IsSharing { get; set; }
    public event Action? ExitRequested;

    public void SetStatus(string text) =>
        TrayText.Set(_icon, AppInfo.Name + (text.Length > 0 ? " — " + text : "") + "\n" + AppInfo.VersionLine);

    public void ShowBalloon(string text, Action? onClick = null)
    {
        _balloonAction = onClick;
        try { _icon.ShowBalloonTip(5000, AppInfo.Name, text, WinForms.ToolTipIcon.Info); } catch { }
    }

    /// <summary>Once per run, the first time the dashboard is closed.</summary>
    public void ShowHiddenHint()
    {
        if (_hintShown) return;
        _hintShown = true;
        _balloonAction = null;
        try
        {
            _icon.ShowBalloonTip(4000, AppInfo.Name,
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
