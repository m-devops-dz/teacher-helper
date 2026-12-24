using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// The keys the teacher presses, shown at the bottom of the teacher's own screen while it is shared. The window is part
/// of the captured picture, so students of any version see it. Clicks go through it.
/// </summary>
sealed class KeyOverlay : Window
{
    static readonly TimeSpan Linger = TimeSpan.FromSeconds(1.8);
    static readonly Brush Yellow = Frozen(0xFF, 0xC9, 0x1F), Dark = Frozen(0x1C, 0x1A, 0x10),
        LightOn = Frozen(0x6B, 0xE6, 0x75), LightOff = Frozen(0xB8, 0xC0, 0xC4);

    readonly TeacherSettings _settings;
    readonly KeyWatcher _watcher;
    readonly DispatcherTimer _hide = new() { Interval = Linger };
    KeyboardPicture? _picture;
    bool _closed;

    public KeyOverlay(TeacherSettings settings)
    {
        _settings = settings;
        Title = "Keys";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI");
        FlowDirection = FlowDirection.LeftToRight; // as on a keyboard, in every language
        SourceInitialized += (_, _) => Native.AddExStyle(new WindowInteropHelper(this).Handle,
            Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        _hide.Tick += (_, _) => HideKeys();

        _watcher = new KeyWatcher(() => _settings.ShowKeys, () => _settings.ShowTyping);
        _watcher.Pressed += combo => Dispatcher.BeginInvoke(new Action(() => ShowKeys(combo)));
        _watcher.Released += () => Dispatcher.BeginInvoke(new Action(() =>
        {
            _hide.Stop();
            if (!_closed) _hide.Start();
        }));
        Closed += (_, _) =>
        {
            _closed = true;
            _watcher.Stop();
            _hide.Stop();
        };
    }

    public void Begin() => _watcher.Start();

    public void HideKeys()
    {
        _hide.Stop();
        if (!_closed) Hide();
    }

    void ShowKeys(KeyCombo combo)
    {
        if (!_closed && _settings.ShowKeys) ShowKeys(combo, _settings.KeysStyle, _settings.KeysSize);
    }

    /// <summary>Settings window: an example with these choices.</summary>
    public void Preview(string style, int size)
    {
        if (_closed) return;
        ShowKeys(new KeyCombo(new List<int> { KeyWatcher.LCtrl, KeyWatcher.LShift }, 0, KeyNames.CurrentLayout()), style, size);
        _hide.Start();
    }

    void ShowKeys(KeyCombo combo, string style, int size)
    {
        _hide.Stop();
        double screenWidth = SystemParameters.PrimaryScreenWidth, screenHeight = SystemParameters.PrimaryScreenHeight;
        var content = Render(combo, style, size, screenWidth, screenHeight, ref _picture);
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var area = SystemParameters.WorkArea;
        Width = Math.Ceiling(content.DesiredSize.Width);
        Height = Math.Ceiling(content.DesiredSize.Height);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Bottom - Height - screenHeight * 0.02;
        Content = content;
        if (!IsVisible) Show();
        // Above full-screen slide shows, which are topmost too.
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    /// <summary>A key that is not on the picture (number pad, right side of the left part): the yellow keys instead.</summary>
    internal static FrameworkElement Render(KeyCombo combo, string style, int size, double screenWidth, double screenHeight,
        ref KeyboardPicture? picture)
    {
        double scale = Math.Max(TeacherSettings.MinKeysSize, Math.Min(TeacherSettings.MaxKeysSize, size)) / 100.0;
        if (style is TeacherSettings.KeysFull or TeacherSettings.KeysLeft)
        {
            bool leftOnly = style == TeacherSettings.KeysLeft;
            if (picture is null || picture.LeftOnly != leftOnly || picture.Layout != combo.Layout)
                picture = new KeyboardPicture(leftOnly, combo.Layout);
            if (picture.Highlight(combo))
            {
                picture.MaxWidth = screenWidth * Math.Min(0.96, (leftOnly ? 0.36 : 0.7) * scale);
                picture.MaxHeight = screenHeight * Math.Min(0.8, 0.5 * scale);
                return picture;
            }
        }
        return BigKeys(combo, screenWidth, scale);
    }

    static FrameworkElement BigKeys(KeyCombo combo, double screenWidth, double scale)
    {
        double size = screenWidth * 0.055 * scale;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(size * 0.15) };
        // AltGr reaches the program as Ctrl + right Alt.
        var names = combo.Text is not null && combo.Modifiers.Contains(KeyWatcher.RAlt)
            ? combo.Modifiers.Where(vk => vk is KeyWatcher.LShift or KeyWatcher.RShift).Select(_ => "Shift").Distinct()
                .Concat(new[] { "AltGr" }).ToList()
            : combo.Modifiers.Select(vk => KeyNames.Of(vk, combo.Layout)).Distinct().ToList();
        if (combo.Key != 0) names.Add(combo.Text ?? KeyNames.Of(combo.Key, combo.Layout));
        bool? locked = combo.Key == KeyWatcher.Caps ? combo.Caps : combo.Key == KeyWatcher.NumLock ? combo.Num : null;
        foreach (var name in names)
        {
            if (row.Children.Count > 0)
                row.Children.Add(new Border // on a dark disc: readable over any background
                {
                    Background = Dark,
                    CornerRadius = new CornerRadius(size),
                    Width = size * 0.8,
                    Height = size * 0.8,
                    Margin = new Thickness(size * 0.18, 0, size * 0.18, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse("M0,5 H10 M5,0 V10"),
                        Stroke = Yellow,
                        StrokeThickness = 2,
                        Stretch = Stretch.Uniform,
                        Margin = new Thickness(size * 0.2),
                    },
                });
            row.Children.Add(new Border
            {
                Background = Yellow,
                BorderBrush = Dark,
                BorderThickness = new Thickness(Math.Max(1, size * 0.03)),
                CornerRadius = new CornerRadius(size * 0.2),
                Padding = new Thickness(size * 0.45, size * 0.12, size * 0.45, size * 0.18),
                MinWidth = size * 1.6,
                Child = new TextBlock
                {
                    Text = name,
                    FontSize = size,
                    FontWeight = FontWeights.Bold,
                    Foreground = Dark,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            });
        }
        if (locked is bool on) // Caps Lock, Num Lock: turned on or off
            row.Children.Add(new Border
            {
                Background = Dark,
                CornerRadius = new CornerRadius(size * 0.2),
                Padding = new Thickness(size * 0.35, size * 0.12, size * 0.35, size * 0.18),
                Margin = new Thickness(size * 0.18, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = on ? L.T("مفعّل") : L.T("متوقف"),
                    FontSize = size * 0.7,
                    FontWeight = FontWeights.Bold,
                    Foreground = on ? LightOn : LightOff,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        return new Viewbox { Child = row, StretchDirection = StretchDirection.DownOnly, MaxWidth = screenWidth * 0.92 };
    }

    internal static Brush Frozen(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
