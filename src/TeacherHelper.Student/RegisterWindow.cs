using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TeacherHelper.Shared;
using Rect = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Student;

/// <summary>
/// The teacher registers the class: the student (or the two students sharing this PC) types their names, the teacher
/// keeps them with this PC's seat. Full screen on top until sent; closes by itself a few seconds later.
/// </summary>
sealed class RegisterWindow : Window
{
    static readonly Brush Accent = Frozen(Color.FromRgb(0x1E, 0x5A, 0xA8));
    static readonly Brush Ink = Frozen(Color.FromRgb(0x1F, 0x29, 0x37));
    static readonly Brush Muted = Frozen(Color.FromRgb(0x6B, 0x72, 0x80));
    static readonly Brush Line = Frozen(Color.FromRgb(0xD5, 0xDB, 0xE5));
    static readonly Brush Red = Frozen(Color.FromRgb(0xD9, 0x53, 0x4F));
    static readonly Brush Green = Frozen(Color.FromRgb(0x2E, 0x9E, 0x62));

    readonly RegisterStartPayload _request;
    readonly Rect _bounds = Screen.PrimaryScreen.Bounds;
    readonly DispatcherTimer _topmost = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly List<TextBox> _boxes = new();
    readonly ContentControl _page = new() { Focusable = false, IsTabStop = false };
    bool _sent;

    public RegisterWindow(RegisterStartPayload request)
    {
        _request = request;
        Title = L.T("تسجيل التلاميذ");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        Foreground = Ink;
        Background = new LinearGradientBrush(Color.FromRgb(0xF0, 0xF4, 0xFA), Color.FromRgb(0xE1, 0xE8, 0xF2), 90);
        Left = _bounds.X;
        Top = _bounds.Y;
        Width = _bounds.Width;
        Height = _bounds.Height;
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _page, Padding = new Thickness(24) };

        ShowForm();
        SourceInitialized += (_, _) => Reassert();
        _topmost.Tick += (_, _) =>
        {
            if (_sent || !IsVisible) return;
            Reassert();
            if (Native.GetForegroundWindow() != Handle) Native.ForceForeground(Handle);
        };
        Loaded += (_, _) => _topmost.Start();
    }

    public string RequestId => _request.Id;
    public bool AllowClose { get; set; }

    /// <summary>The names typed (one or two), trimmed.</summary>
    public event Action<List<string>>? NamesEntered;

    void ShowForm()
    {
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = L.T("تسجيل الحضور"), FontSize = 30, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center,
        });
        if (!string.IsNullOrWhiteSpace(_request.ClassName))
            body.Children.Add(new TextBlock
            {
                Text = _request.ClassName, FontSize = 20, Foreground = Accent, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0),
            });
        body.Children.Add(new TextBlock
        {
            Text = L.T("اكتب اسمك ولقبك كما تريد أن يظهر عند الأستاذ."), FontSize = 16, Foreground = Muted,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 22), TextWrapping = TextWrapping.Wrap,
        });

        int count = Math.Max(1, Math.Min(2, _request.MaxNames));
        for (int i = 0; i < count; i++)
        {
            body.Children.Add(new TextBlock
            {
                Text = i == 0 ? L.T("الاسم واللقب:") : L.T("إذا كنتما اثنين على هذا الحاسوب، اسم الزميل الثاني ولقبه (اختياري):"),
                FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, i == 0 ? 0 : 18, 0, 8), TextWrapping = TextWrapping.Wrap,
            });
            var box = new TextBox
            {
                Text = i < _request.Names.Count ? _request.Names[i] : "", FontSize = 24, BorderThickness = new Thickness(0),
                Background = Brushes.Transparent, Padding = new Thickness(6, 4, 6, 4), Foreground = Ink, MaxLength = 60,
            };
            var frame = new Border { BorderBrush = Line, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(12), Padding = new Thickness(6), Background = Brushes.White, Child = box };
            box.GotKeyboardFocus += (_, _) => frame.BorderBrush = Accent;
            box.LostKeyboardFocus += (_, _) => frame.BorderBrush = Line;
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Send(); };
            box.Tag = frame;
            _boxes.Add(box);
            body.Children.Add(frame);
        }

        var send = new Button
        {
            Content = new TextBlock { Text = L.T("تسجيل"), FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
            Background = Accent, BorderBrush = Accent, Padding = new Thickness(30, 10, 30, 11), Margin = new Thickness(0, 26, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand,
        };
        send.Click += (_, _) => Send();
        body.Children.Add(send);

        _page.Content = Card(body);
        Dispatcher.BeginInvoke(new Action(() => _boxes[0].Focus()), DispatcherPriority.Input);
    }

    void Send()
    {
        if (_sent) return;
        var names = _boxes.Select(b => Clean(b.Text)).ToList();
        if (names[0].Length < 3)
        {
            ((Border)_boxes[0].Tag).BorderBrush = Red;
            _boxes[0].Focus();
            return;
        }
        var list = names.Where(n => n.Length >= 3).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        _sent = true;
        NamesEntered?.Invoke(list);

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = "✓", FontSize = 54, Foreground = Green, HorizontalAlignment = HorizontalAlignment.Center });
        body.Children.Add(new TextBlock
        {
            Text = L.T("تم التسجيل"), FontSize = 28, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center,
        });
        body.Children.Add(new TextBlock
        {
            Text = string.Join("\n", list), FontSize = 20, Foreground = Accent, TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0),
        });
        _page.Content = Card(body);
        var close = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        close.Tick += (_, _) =>
        {
            close.Stop();
            AllowClose = true;
            Close();
        };
        close.Start();
    }

    /// <summary>One space between words, no tabs or line breaks.</summary>
    static string Clean(string s) =>
        string.Join(" ", (s ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));

    static UIElement Card(UIElement content) => new Border
    {
        MaxWidth = 640, Margin = new Thickness(0, 60, 0, 0), VerticalAlignment = VerticalAlignment.Top,
        Background = Brushes.White, CornerRadius = new CornerRadius(18), BorderBrush = Frozen(Color.FromRgb(0xE3, 0xE8, 0xF0)),
        BorderThickness = new Thickness(1), Padding = new Thickness(40, 32, 40, 32), Child = content,
    };

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    IntPtr Handle => new WindowInteropHelper(this).Handle;

    void Reassert()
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

    protected override void OnClosed(EventArgs e)
    {
        _topmost.Stop();
        base.OnClosed(e);
    }
}
