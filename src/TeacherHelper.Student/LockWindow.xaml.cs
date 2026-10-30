using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using TeacherHelper.Shared;
using Rect = System.Drawing.Rectangle;

namespace TeacherHelper.Student;

public partial class LockWindow : Window
{
    readonly Rect _bounds;

    public LockWindow(Rect bounds)
    {
        InitializeComponent();
        _bounds = bounds;
        Left = bounds.X;
        Top = bounds.Y;
        Width = bounds.Width;
        Height = bounds.Height;
        SourceInitialized += (_, _) => Reassert();
    }

    public bool AllowClose { get; set; }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public void Apply(LockPayload info, string? imagePath)
    {
        Message.Text = info.Text;
        Message.FontSize = info.FontSize > 8 ? info.FontSize : 64;
        BackgroundImage.Source = LoadImage(imagePath);
        Shade.Visibility = BackgroundImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Covers the monitor in physical pixels (DPI independent) and stays above everything else.</summary>
    public void Reassert()
    {
        var h = Handle;
        if (h == IntPtr.Zero) return;
        Native.SetWindowPos(h, Native.HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
            Native.SWP_SHOWWINDOW | Native.SWP_NOACTIVATE);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose) e.Cancel = true;
        base.OnClosing(e);
    }

    static BitmapImage? LoadImage(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad; // do not keep the file locked
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception ex)
        {
            Log.Error("Lock image could not be loaded", ex);
            return null;
        }
    }
}
