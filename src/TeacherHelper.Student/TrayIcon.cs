using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace TeacherHelper.Student;

/// <summary>Notification-area icon: shows the connection state; exiting requires the class password.</summary>
sealed class TrayIcon : IDisposable
{
    readonly WinForms.NotifyIcon _icon;
    readonly WinForms.ToolStripMenuItem _status;
    readonly Icon _online = MakeIcon(Color.FromArgb(58, 160, 216));
    readonly Icon _offline = MakeIcon(Color.FromArgb(140, 140, 140));

    public TrayIcon()
    {
        var menu = new WinForms.ContextMenuStrip { RightToLeft = WinForms.RightToLeft.Yes };
        _status = new WinForms.ToolStripMenuItem("غير متصل بالأستاذ") { Enabled = false };
        menu.Items.Add(_status);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("خروج (للأستاذ فقط)...", null, (_, _) => ExitRequested?.Invoke());

        _icon = new WinForms.NotifyIcon
        {
            Icon = _offline,
            Text = "مساعد الأستاذ",
            ContextMenuStrip = menu,
            Visible = true,
        };
    }

    public event Action? ExitRequested;

    public void SetStatus(string text, bool connected)
    {
        _status.Text = text;
        var tip = "مساعد الأستاذ — " + text;
        _icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        _icon.Icon = connected ? _online : _offline;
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
