using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Small notice in the corner of the screen while the PC is off the class Wi-Fi. It never takes the focus or
/// blocks the PC, and the student cannot close it: it goes away once the PC is back on an allowed network.
/// </summary>
sealed class WifiWarningWindow : Window
{
    readonly TextBlock _warning = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _status = new() { FontSize = 13, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)) };
    readonly DispatcherTimer _topmost = new() { Interval = TimeSpan.FromSeconds(2) };

    public WifiWarningWindow()
    {
        Title = L.AppName;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        Width = 380;
        SizeToContent = SizeToContent.Height;
        Background = Brushes.Transparent;
        AllowsTransparency = true;

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xE0)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x00)),
            BorderThickness = new Thickness(5, 1, 1, 1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(14, 10, 14, 12),
            Child = new StackPanel { Children = { _warning, _status } },
        };

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.AddExStyle(h, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        };
        Loaded += (_, _) => PlaceInCorner();
        SizeChanged += (_, _) => PlaceInCorner();
        _topmost.Tick += (_, _) => Native.MakeTopmost(new WindowInteropHelper(this).Handle);
        _topmost.Start();
    }

    bool _closing;

    public void SetText(string warning, string status)
    {
        _warning.Text = warning;
        _warning.FlowDirection = L.FlowOf(warning); // the teacher's own words
        _status.Text = status;
    }

    void PlaceInCorner()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 12;
        Top = area.Bottom - ActualHeight - 12;
    }

    public new void Close()
    {
        _closing = true;
        _topmost.Stop();
        base.Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closing) e.Cancel = true; // Alt+F4
        base.OnClosing(e);
    }
}
