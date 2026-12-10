using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// "Close the share" at the top of the screen, above the teacher's screen, while the teacher allows it. Clicks are
/// blocked during a share (<see cref="InputBlocker"/>): they pass on this button only.
/// </summary>
sealed class CloseShareButton : Window
{
    readonly DispatcherTimer _topmost = new() { Interval = TimeSpan.FromMilliseconds(300) };

    public CloseShareButton()
    {
        Title = AppInfo.Name;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = new FontFamily("Segoe UI");

        var text = new TextBlock
        {
            Text = "✕  إغلاق العرض",
            Foreground = Brushes.White,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
        };
        var pill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0xC6, 0x28, 0x28)),
            CornerRadius = new CornerRadius(0, 0, 12, 12),
            Padding = new Thickness(22, 8, 22, 10),
            Cursor = Cursors.Hand,
            Child = text,
            ToolTip = "سمح لك الأستاذ بإغلاق شاشته",
        };
        pill.MouseEnter += (_, _) => pill.Opacity = 0.85;
        pill.MouseLeave += (_, _) => pill.Opacity = 1;
        pill.MouseLeftButtonUp += (_, _) => Clicked?.Invoke();
        Content = pill;

        SourceInitialized += (_, _) =>
            Native.AddExStyle(new WindowInteropHelper(this).Handle, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        Loaded += (_, _) => Place();
        SizeChanged += (_, _) => Place();
        // The player is made topmost (and brought forward) every second: stay above it.
        _topmost.Tick += (_, _) => Raise();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _topmost.Start();
            else
            {
                _topmost.Stop();
                InputBlocker.Clickable = default;
            }
        };
    }

    public event Action? Clicked;

    void Place()
    {
        Left = (SystemParameters.PrimaryScreenWidth - ActualWidth) / 2;
        Top = 0;
        Raise();
    }

    public void Raise()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero || !IsVisible) return;
        Native.SetWindowPos(h, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        if (Native.GetWindowRect(h, out var r)) InputBlocker.Clickable = r;
    }
}
