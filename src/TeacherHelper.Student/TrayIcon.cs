using System.Drawing;
using System.Drawing.Drawing2D;
using TeacherHelper.Shared;
using WinForms = System.Windows.Forms;

namespace TeacherHelper.Student;

/// <summary>
/// Notification-area icon: shows the connection state, lets the student ask for help (menu or double-click);
/// exiting requires the class password.
/// </summary>
sealed class TrayIcon : IDisposable
{
    readonly WinForms.NotifyIcon _icon;
    readonly WinForms.ToolStripMenuItem _status;
    readonly WinForms.ToolStripMenuItem _help;
    readonly WinForms.ToolStripMenuItem _password;
    readonly WinForms.ToolStripMenuItem _sendFile;
    readonly WinForms.ToolStripMenuItem _exit;
    readonly WinForms.ContextMenuStrip _menu;
    readonly Icon _online = MakeIcon(Color.FromArgb(58, 160, 216));
    readonly Icon _offline = MakeIcon(Color.FromArgb(140, 140, 140));
    readonly Icon _hand = MakeIcon(Color.FromArgb(230, 130, 0));
    bool _connected, _helpRaised;

    public TrayIcon()
    {
        var menu = _menu = new WinForms.ContextMenuStrip();
        _status = new WinForms.ToolStripMenuItem("") { Enabled = false };
        menu.Items.Add(_status);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        _sendFile = new WinForms.ToolStripMenuItem("", null, (_, _) => SendFileRequested?.Invoke());
        menu.Items.Add(_sendFile);
        _help = new WinForms.ToolStripMenuItem("", null, (_, _) => HelpToggled?.Invoke());
        menu.Items.Add(_help);
        _password = new WinForms.ToolStripMenuItem("", null, (_, _) => PasswordFixRequested?.Invoke()) { Visible = false };
        menu.Items.Add(_password);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        _exit = new WinForms.ToolStripMenuItem("", null, (_, _) => ExitRequested?.Invoke());
        menu.Items.Add(_exit);

        _icon = new WinForms.NotifyIcon
        {
            Icon = _offline,
            ContextMenuStrip = menu,
            Visible = true,
        };
        Relabel();
        SetStatus(L.T("غير متصل بالأستاذ"), false);
        _icon.DoubleClick += (_, _) => HelpToggled?.Invoke();
    }

    /// <summary>The menu in the current language (after the teacher changed it). The status is set again by the caller.</summary>
    public void Relabel()
    {
        _menu.RightToLeft = L.WinFormsRtl;
        _sendFile.Text = L.T("إرسال ملف إلى الأستاذ...");
        _password.Text = L.T("إدخال كلمة سر القسم الصحيحة...");
        _exit.Text = L.T("خروج (للأستاذ فقط)...");
        _help.Text = _helpRaised ? L.T("إلغاء طلب المساعدة") : L.T("طلب مساعدة من الأستاذ");
    }

    public event Action? ExitRequested;

    /// <summary>The student wants to pick file(s) to send to the teacher.</summary>
    public event Action? SendFileRequested;

    /// <summary>The student asked for help, or took the request back.</summary>
    public event Action? HelpToggled;

    /// <summary>The teacher refused this PC's class password and someone wants to type the right one.</summary>
    public event Action? PasswordFixRequested;

    /// <summary>Only offered while the teacher refuses the PC, so it cannot be used to leave the class.</summary>
    public void SetPasswordFix(bool offered) => _password.Visible = offered;

    public void ShowWarning(string text)
    {
        try { _icon.ShowBalloonTip(8000, L.AppName, text, WinForms.ToolTipIcon.Warning); } catch { }
    }

    public void SetHelp(bool raised)
    {
        _helpRaised = raised;
        _help.Text = raised ? L.T("إلغاء طلب المساعدة") : L.T("طلب مساعدة من الأستاذ");
        UpdateIcon();
    }

    public void ShowBalloon(string text)
    {
        try { _icon.ShowBalloonTip(3000, L.AppName, text, WinForms.ToolTipIcon.Info); } catch { }
    }

    void UpdateIcon() => _icon.Icon = _helpRaised ? _hand : _connected ? _online : _offline;

    public void SetStatus(string text, bool connected)
    {
        _status.Text = text;
        TrayText.Set(_icon, L.AppName + " — " + text + "\n" + AppInfo.VersionLine);
        _connected = connected;
        UpdateIcon();
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }

    /// <summary>A small monitor glyph so no .ico file has to be shipped next to the exe.</summary>
    static Icon MakeIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(color);
            using var white = new SolidBrush(Color.White);
            g.FillRectangle(fill, 2, 4, 28, 19);
            g.FillRectangle(white, 5, 7, 22, 13);
            g.FillRectangle(fill, 13, 23, 6, 4);
            g.FillRectangle(fill, 8, 27, 16, 3);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
