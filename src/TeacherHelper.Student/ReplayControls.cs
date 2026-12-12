using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using TeacherHelper.Shared;
using Path = System.Windows.Shapes.Path;

namespace TeacherHelper.Student;

/// <summary>
/// The replay's buttons, along the bottom of the player's video (<see cref="ReplayPlayer"/>): back 10 s, pause /
/// play, forward 10 s, and a timeline to click on. Owned by the player's window; clicks leave the keyboard to it.
/// </summary>
sealed class ReplayControls : Window
{
    public const double BarHeight = 44;

    static readonly Brush Fill = Frozen(Color.FromArgb(0xD8, 0x14, 0x18, 0x20));
    static readonly Brush Track = Frozen(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF));
    static readonly Brush Done = Frozen(Color.FromRgb(0xE8, 0x74, 0x3B));
    static readonly Geometry PauseGlyph = Geometry.Parse("M0,0 L4,0 L4,14 L0,14 Z M8,0 L12,0 L12,14 L8,14 Z");
    static readonly Geometry PlayGlyph = Geometry.Parse("M0,0 L12,7 L0,14 Z");

    readonly Path _playPause = new() { Fill = Brushes.White, Width = 12, Height = 14, Data = PauseGlyph };
    readonly Border _track = new() { Background = Track, Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
    readonly Border _done = new() { Background = Done, Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    readonly Border _knob = new() { Background = Brushes.White, Width = 14, Height = 14, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _time = new() { Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 12, 0) };
    readonly Grid _timeline = new() { Cursor = Cursors.Hand, Background = Brushes.Transparent, Margin = new Thickness(8, 0, 0, 0) };
    double _fraction;
    bool _paused;

    public ReplayControls()
    {
        Title = L.T("إعادة مشاهدة العرض");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        FlowDirection = FlowDirection.LeftToRight; // a timeline runs left to right, as in every player
        FontFamily = new FontFamily("Segoe UI");

        var back = Button(SkipGlyph(back: true), L.T("ترجيع 10 ثوانٍ (السهم الأيسر)"), () => SkipRequested?.Invoke(-1));
        var play = Button(_playPause, L.T("إيقاف مؤقت / متابعة (المسافة)"), () =>
        {
            _paused = !_paused;
            _playPause.Data = _paused ? PlayGlyph : PauseGlyph;
            PauseRequested?.Invoke();
        });
        var forward = Button(SkipGlyph(back: false), L.T("تقديم 10 ثوانٍ (السهم الأيمن)"), () => SkipRequested?.Invoke(1));

        _timeline.Children.Add(_track);
        _timeline.Children.Add(_done);
        _timeline.Children.Add(_knob);
        _timeline.ToolTip = L.T("انقر للانتقال إلى هذه اللحظة");
        _timeline.MouseLeftButtonUp += (_, e) =>
        {
            double w = _timeline.ActualWidth;
            if (w <= 0) return;
            double f = Math.Max(0, Math.Min(1, e.GetPosition(_timeline).X / w));
            ShowFraction(f);
            _paused = false;
            _playPause.Data = PauseGlyph;
            SeekRequested?.Invoke(f);
        };
        _timeline.SizeChanged += (_, _) => ShowFraction(_fraction);

        var row = new DockPanel { LastChildFill = true };
        foreach (var b in new UIElement[] { back, play, forward }) { DockPanel.SetDock(b, Dock.Left); row.Children.Add(b); }
        DockPanel.SetDock(_time, Dock.Right);
        row.Children.Add(_time);
        row.Children.Add(_timeline);

        Content = new Border { Background = Fill, Padding = new Thickness(6, 0, 0, 0), Child = row };

        SourceInitialized += (_, _) =>
            Native.AddExStyle(new WindowInteropHelper(this).Handle, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
    }

    /// <summary>-1: back, +1: forward.</summary>
    public event Action<int>? SkipRequested;
    public event Action? PauseRequested;

    /// <summary>A point of the timeline (0..1) was clicked.</summary>
    public event Action<double>? SeekRequested;

    public void Update(double position, double duration)
    {
        if (duration <= 0) return;
        _time.Text = $"{Clock(position)} / {Clock(duration)}";
        ShowFraction(position / duration);
    }

    void ShowFraction(double fraction)
    {
        _fraction = Math.Max(0, Math.Min(1, fraction));
        double w = _timeline.ActualWidth;
        _done.Width = w * _fraction;
        _knob.Margin = new Thickness(Math.Max(0, w * _fraction - _knob.Width / 2), 0, 0, 0);
    }

    static string Clock(double seconds)
    {
        int s = (int)Math.Max(0, seconds);
        return $"{s / 60}:{s % 60:00}";
    }

    static Border Button(UIElement glyph, string tip, Action click)
    {
        var b = new Border
        {
            Width = 40,
            Height = BarHeight,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = tip,
            Child = glyph,
        };
        if (glyph is FrameworkElement f)
        {
            f.HorizontalAlignment = HorizontalAlignment.Center;
            f.VerticalAlignment = VerticalAlignment.Center;
        }
        b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    /// <summary>Two triangles (⏪ / ⏩) with "10" under them.</summary>
    static UIElement SkipGlyph(bool back)
    {
        var arrows = new Path
        {
            Fill = Brushes.White,
            Width = 18,
            Height = 10,
            Stretch = Stretch.Uniform,
            Data = Geometry.Parse(back ? "M9,0 L0,5 L9,10 Z M18,0 L9,5 L18,10 Z" : "M0,0 L9,5 L0,10 Z M9,0 L18,5 L9,10 Z"),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var panel = new StackPanel();
        panel.Children.Add(arrows);
        panel.Children.Add(new TextBlock { Text = "10", Foreground = Brushes.White, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center });
        return panel;
    }

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
