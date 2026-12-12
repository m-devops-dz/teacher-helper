using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TeacherHelper.Shared;
using Path = System.Windows.Shapes.Path;

namespace TeacherHelper.Student;

/// <summary>
/// "Watch the share again": a small button at the bottom left of the screen, above every program, once the teacher's
/// share has ended. A click opens the recording (<see cref="ReplayPlayer"/>); it can be dragged elsewhere. Only the
/// teacher removes it (or the next share replaces it). Clicks never take the keyboard from the student's program.
/// <para>
/// After <see cref="CompactAfter"/> it shrinks to a small see-through play icon, so it does not get in the way of the
/// student's work; under the mouse it shows in full again.
/// </para>
/// </summary>
sealed class ReplayButton : Window
{
    const double EdgeGap = 6, BottomGap = 70;

    static readonly TimeSpan CompactAfter = TimeSpan.FromSeconds(15);
    static readonly Brush FullBackground = Frozen(Color.FromArgb(0xEE, 0x1F, 0x29, 0x37));
    static readonly Brush CompactBackground = Frozen(Color.FromArgb(0x66, 0x1F, 0x29, 0x37));

    readonly DispatcherTimer _topmost = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _compact = new() { Interval = CompactAfter };
    readonly Border _pill;
    readonly FrameworkElement _text;
    Point _pressedAt;
    bool _pressed, _moved;

    public ReplayButton(double seconds)
    {
        Title = L.T("إعادة مشاهدة العرض");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI");

        var play = new Path
        {
            Data = Geometry.Parse("M0,0 L12,7 L0,14 Z"),
            Fill = Brushes.White,
            Width = 12,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 0),
            FlowDirection = FlowDirection.LeftToRight,
        };
        var circle = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Color.FromRgb(0xE8, 0x74, 0x3B)),
            Child = new Grid { Children = { play }, Margin = new Thickness(11, 0, 7, 0) },
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) };
        text.Children.Add(new TextBlock { Text = L.T("إعادة مشاهدة العرض"), Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = Duration(seconds), Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xD0, 0xDA)), FontSize = 12 });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(circle);
        row.Children.Add(text);

        _pill = new Border
        {
            Background = FullBackground,
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(6, 6, 14, 6),
            Cursor = Cursors.Hand,
            Child = row,
            ToolTip = L.T("انقر لمشاهدة ما عرضه الأستاذ مرة أخرى.\nالمسافة: إيقاف مؤقت / متابعة — الأسهم: ترجيع / تقديم — نقرتان: ملء الشاشة.\nيمكنك سحب هذا الزر إلى مكان آخر."),
        };
        ToolTipService.SetInitialShowDelay(_pill, 300);
        _text = text;
        _compact.Tick += (_, _) => SetCompact(true);
        _pill.MouseEnter += (_, _) =>
        {
            _compact.Stop();
            SetCompact(false);
        };
        _pill.MouseLeave += (_, _) =>
        {
            if (!_pressed) _compact.Start();
        };
        _pill.MouseLeftButtonDown += (_, e) =>
        {
            _pressed = true;
            _pressedAt = e.GetPosition(this);
        };
        _pill.MouseMove += (_, e) =>
        {
            if (!_pressed || e.LeftButton != MouseButtonState.Pressed) return;
            var at = e.GetPosition(this);
            if (Math.Abs(at.X - _pressedAt.X) < 5 && Math.Abs(at.Y - _pressedAt.Y) < 5) return;
            _pressed = false; // a drag, not a click
            try { DragMove(); } catch (InvalidOperationException) { } // button already released
            _moved = true;
            KeepOnScreen();
        };
        _pill.MouseLeftButtonUp += (_, _) =>
        {
            if (!_pressed) return;
            _pressed = false;
            Clicked?.Invoke();
        };
        Content = _pill;

        SourceInitialized += (_, _) =>
            Native.AddExStyle(new WindowInteropHelper(this).Handle, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        Loaded += (_, _) => Place();
        _topmost.Tick += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            if (IsVisible && h != IntPtr.Zero) Native.MakeTopmost(h);
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _topmost.Start();
                SetCompact(false); // a new share's button is seen in full first
                _compact.Start();
            }
            else
            {
                _topmost.Stop();
                _compact.Stop();
            }
        };
        Closed += (_, _) =>
        {
            _topmost.Stop();
            _compact.Stop();
        };
    }

    public event Action? Clicked;

    /// <summary>Small and see-through (only the play icon), or in full with its text.</summary>
    void SetCompact(bool compact)
    {
        _compact.Stop();
        _text.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _pill.Padding = compact ? new Thickness(4) : new Thickness(6, 6, 14, 6);
        _pill.Background = compact ? CompactBackground : FullBackground;
        _pill.Opacity = compact ? 0.55 : 1;
    }

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    void Place()
    {
        if (_moved) return;
        var area = SystemParameters.WorkArea;
        Left = area.Left + EdgeGap;
        Top = area.Bottom - ActualHeight - BottomGap;
    }

    /// <summary>Never dragged (even partly) off the screen: the student would lose the button.</summary>
    void KeepOnScreen()
    {
        var area = SystemParameters.WorkArea;
        double left = Math.Max(area.Left, Math.Min(Left, area.Right - ActualWidth));
        double top = Math.Max(area.Top, Math.Min(Top, area.Bottom - ActualHeight));
        if (double.IsNaN(left) || double.IsNaN(top)) return;
        Left = left;
        Top = top;
    }

    static string Duration(double seconds)
    {
        int s = (int)Math.Round(seconds);
        return s < 60 ? L.T("{0} ثانية", s) : L.T("{0}:{1:00} دقيقة", s / 60, s % 60);
    }
}
