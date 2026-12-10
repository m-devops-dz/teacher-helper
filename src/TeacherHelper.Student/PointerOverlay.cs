using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using TeacherHelper.Shared;
using Rect = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Student;

/// <summary>
/// Transparent, click-through layer over the primary screen while the teacher watches this PC: the teacher's
/// mouse appears as a big arrow, and a click as a mouse with the pressed button in red ("click here").
/// The student's own mouse is not touched. A small badge tells the student they are being watched.
/// </summary>
sealed class PointerOverlay : Window
{
    const double ArrowSize = 72;
    /// <summary>The pointer stays where the teacher left it (to show a button); this only covers a lost "hide" message.</summary>
    static readonly TimeSpan HideAfter = TimeSpan.FromSeconds(60);
    internal static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xE5, 0x23, 0x23));

    readonly Rect _bounds = Screen.PrimaryScreen.Bounds;
    readonly Canvas _canvas = new();
    readonly Canvas _arrow = Arrow();
    readonly Canvas _mouse;
    readonly Path _leftButton, _rightButton;
    readonly Border _badge;
    readonly TextBlock _badgeText = new() { Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    DateTime _lastUpdate;

    public PointerOverlay()
    {
        Title = AppInfo.Name;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Left = _bounds.X;
        Top = _bounds.Y;
        Width = _bounds.Width;
        Height = _bounds.Height;

        _mouse = MouseGlyph(out _leftButton, out _rightButton);
        _arrow.Visibility = Visibility.Collapsed;
        _mouse.Visibility = Visibility.Collapsed;
        _canvas.Children.Add(_arrow);
        _canvas.Children.Add(_mouse);

        _badge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x1E, 0x5A, 0xA8)),
            CornerRadius = new CornerRadius(0, 0, 6, 0),
            Padding = new Thickness(10, 5, 10, 5),
            FlowDirection = FlowDirection.RightToLeft,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Eye(), _badgeText },
            },
            Visibility = Visibility.Collapsed,
        };
        _canvas.Children.Add(_badge);
        Content = _canvas;

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.AddExStyle(h, Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            // Windows 10 2004+: keep the overlay out of the picture sent to the teacher (no second, late pointer).
            try { Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE); } catch { }
            Raise();
        };
        _timer.Tick += (_, _) =>
        {
            if (DateTime.Now - _lastUpdate > HideAfter) HidePointer(); // the teacher's PC went away without saying so
            Raise();
        };
    }

    /// <summary>Shows the layer; <paramref name="notice"/>: the badge text, null = no badge.</summary>
    public void Begin(string? notice)
    {
        SetNotice(notice);
        if (!IsVisible) Show();
        _timer.Start();
    }

    public void SetNotice(string? notice)
    {
        _badgeText.Text = notice ?? "";
        _badge.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void End()
    {
        _timer.Stop();
        HidePointer();
        Hide();
    }

    /// <summary>Above the lock screen and the quiz, which also re-assert themselves as topmost.</summary>
    public void Raise()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero || !IsVisible) return;
        Native.SetWindowPos(h, Native.HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public void Update(PointerPayload p)
    {
        _lastUpdate = DateTime.Now;
        if (!p.Visible)
        {
            HidePointer();
            return;
        }
        double x = Math.Max(0, Math.Min(1, p.X)) * ActualWidth, y = Math.Max(0, Math.Min(1, p.Y)) * ActualHeight;
        bool pressed = p.Button is PointerButton.Left or PointerButton.Right;
        _arrow.Visibility = pressed ? Visibility.Collapsed : Visibility.Visible;
        _mouse.Visibility = pressed ? Visibility.Visible : Visibility.Collapsed;
        if (pressed)
        {
            _leftButton.Fill = p.Button == PointerButton.Left ? Red : Brushes.White;
            _rightButton.Fill = p.Button == PointerButton.Right ? Red : Brushes.White;
            Canvas.SetLeft(_mouse, x - 30);
            Canvas.SetTop(_mouse, y - 10);
        }
        else
        {
            Canvas.SetLeft(_arrow, x);
            Canvas.SetTop(_arrow, y);
        }
    }

    void HidePointer()
    {
        _arrow.Visibility = Visibility.Collapsed;
        _mouse.Visibility = Visibility.Collapsed;
    }

    /// <summary>Classic arrow, tip at (0,0): white with a thick dark outline and a yellow halo, seen on any background.</summary>
    static Canvas Arrow()
    {
        var geometry = Geometry.Parse("M0,0 L0,52 L13,40 L22,62 L32,58 L23,37 L40,37 Z");
        double scale = ArrowSize / 62;
        var transform = new ScaleTransform(scale, scale);
        var halo = new Path
        {
            Data = geometry, Stroke = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xD6, 0x00)), StrokeThickness = 9,
            StrokeLineJoin = PenLineJoin.Round, RenderTransform = transform,
        };
        var body = new Path
        {
            Data = geometry, Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 3,
            StrokeLineJoin = PenLineJoin.Round, RenderTransform = transform,
        };
        return new Canvas { Children = { halo, body } };
    }

    /// <summary>A computer mouse (60×90) whose buttons can be filled in red.</summary>
    /// <summary>A mouse, 60 x 90, buttons on top; also used for the teacher's clicks while sharing.</summary>
    internal static Canvas MouseGlyph(out Path left, out Path right)
    {
        var halo = new Path
        {
            Data = Geometry.Parse("M30,0 C10,0 0,14 0,34 L0,60 C0,78 13,90 30,90 C47,90 60,78 60,60 L60,34 C60,14 50,0 30,0 Z"),
            Stroke = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xD6, 0x00)), StrokeThickness = 9,
        };
        var body = new Path
        {
            Data = Geometry.Parse("M0,36 L60,36 L60,60 C60,78 47,90 30,90 C13,90 0,78 0,60 Z"),
            Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 3,
        };
        left = new Path { Data = Geometry.Parse("M30,0 C10,0 0,14 0,34 L0,36 L30,36 Z"), Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 3 };
        right = new Path { Data = Geometry.Parse("M30,0 C50,0 60,14 60,34 L60,36 L30,36 Z"), Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 3 };
        return new Canvas { Children = { halo, body, left, right } };
    }

    static UIElement Eye() => new Path
    {
        Data = Geometry.Parse("M0,7 C4,1 16,1 20,7 C16,13 4,13 0,7 Z M10,3.5 A3.5,3.5 0 1 0 10,10.5 A3.5,3.5 0 1 0 10,3.5 Z"),
        Fill = Brushes.White,
        Width = 20,
        Height = 14,
        Stretch = Stretch.Uniform,
        Margin = new Thickness(0, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
