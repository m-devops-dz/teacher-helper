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

    /// <summary>Shown as the lock screen (the window is kept hidden between locks).</summary>
    bool _locked;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public void EnsureHandle() => new WindowInteropHelper(this).EnsureHandle();

    public void Apply(LockPayload info, BitmapSource? image)
    {
        var text = info.Text;
        if (Message.Text != text) Message.Text = text;
        // The teacher's own words: their direction, not the program's.
        Message.FlowDirection = L.FlowOf(text);
        double size = info.FontSize > 8 ? info.FontSize : 64;
        if (Message.FontSize != size) Message.FontSize = size;
        SetImage(image);
    }

    public void SetImage(BitmapSource? image)
    {
        if (BackgroundImage.Source == image) return;
        BackgroundImage.Source = image;
        Shade.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void ShowLocked()
    {
        _locked = true;
        Show();
        Reassert();
    }

    public void HideUnlocked()
    {
        _locked = false;
        Hide();
    }

    /// <summary>Covers the monitor in physical pixels (DPI independent) and stays above everything else.</summary>
    public void Reassert()
    {
        var h = Handle;
        if (h == IntPtr.Zero || !_locked) return;
        Native.SetWindowPos(h, Native.HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
            Native.SWP_SHOWWINDOW | Native.SWP_NOACTIVATE);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose) e.Cancel = true;
        base.OnClosing(e);
    }

    public static BitmapImage? LoadImage(string path)
    {
        if (!File.Exists(path)) return null;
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
