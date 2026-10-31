using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeacherHelper.Shared;
using Rect = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Student;

/// <summary>
/// Full-screen quiz: the student types their name, then answers the questions (in a random order, different on
/// each PC). Every choice goes to the teacher at once, so the teacher sees the answers live and nothing is lost
/// if the PC reboots (the teacher resends the quiz with the answers already given).
/// </summary>
sealed class QuizWindow : Window
{
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8));
    static readonly Brush Chosen = new SolidColorBrush(Color.FromRgb(0xD6, 0xEA, 0xFB));
    static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77));
    static readonly Brush ClockNormal = new SolidColorBrush(Color.FromRgb(0x16, 0x45, 0x82));
    static readonly Brush ClockLow = new SolidColorBrush(Color.FromRgb(0xD9, 0x53, 0x4F));

    readonly QuizStartPayload _quiz;
    readonly List<QuizQuestionPayload> _order;
    readonly Dictionary<string, string> _answers;
    readonly Dictionary<string, List<QuizAnswerChoice>> _choiceOrder = new();
    readonly Rect _bounds = Screen.PrimaryScreen.Bounds;
    readonly DispatcherTimer _topmost = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly ContentControl _page = new() { IsTabStop = false, Focusable = false };
    readonly TextBlock _header = new() { FontSize = 18, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    int _index;
    bool _submitted, _asking;
    TextBlock? _scoreText;

    // Time limit: counted with a stopwatch (changing the PC clock changes nothing). Null = no limit.
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Stopwatch _since = new();
    int? _secondsAtStart;
    readonly Border _clockBox = new() { Background = ClockNormal, CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 4, 12, 4) };
    readonly TextBlock _clockText = new() { FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Brushes.White, FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _clockToggle = new()
    {
        FontSize = 13, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0), Focusable = false,
        Background = Brushes.Transparent, Foreground = Brushes.White, BorderBrush = Brushes.White, Cursor = Cursors.Hand,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly StackPanel _clockPanel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 0), MinHeight = 37, Visibility = Visibility.Collapsed };
    bool _clockHidden, _lastMinuteShown;

    public QuizWindow(QuizStartPayload quiz)
    {
        _quiz = quiz;
        _answers = new Dictionary<string, string>(quiz.Answers ?? new Dictionary<string, string>());
        var random = new Random();
        _order = quiz.Questions.OrderBy(_ => random.Next()).ToList();
        foreach (var q in quiz.Questions)
            _choiceOrder[q.Id] = quiz.ShuffleAnswers ? q.Answers.OrderBy(_ => random.Next()).ToList() : q.Answers.ToList();

        Title = quiz.Title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF7));
        Left = _bounds.X;
        Top = _bounds.Y;
        Width = _bounds.Width;
        Height = _bounds.Height;

        var bar = new Border { Background = Accent, Padding = new Thickness(24, 12, 24, 12) };
        bar.Child = new DockPanel
        {
            Children =
            {
                Docked(new TextBlock { Text = quiz.Title, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Brushes.White }, Dock.Right),
                Docked(_clockPanel, Dock.Left),
                _header,
            },
        };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(new ScrollViewer
        {
            Focusable = false, // Tab goes straight to the answers
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _page,
            Padding = new Thickness(32, 20, 32, 20),
        });
        Content = root;

        _clockBox.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = "الوقت المتبقي", FontSize = 15, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) },
                _clockText,
            },
        };
        _clockPanel.Children.Add(_clockBox);
        _clockPanel.Children.Add(_clockToggle);
        _clockToggle.Click += (_, _) =>
        {
            _clockHidden = !_clockHidden;
            UpdateClock();
        };
        _clock.Tick += (_, _) => UpdateClock();
        SetTimeLeft(quiz.SecondsLeft);

        SourceInitialized += (_, _) => Reassert();
        _topmost.Tick += (_, _) => KeepInFront();
        Loaded += (_, _) =>
        {
            _topmost.Start();
            _clock.Start();
            UpdateClock(); // time already over (PC rebooted after the end): hands in at once
        };
        ShowNamePage();
    }

    public string QuizId => _quiz.QuizId;
    public string? StudentName { get; private set; }
    public IReadOnlyDictionary<string, string> Answers => _answers;
    public bool IsSubmitted => _submitted;

    /// <summary>Handed in by the end of the time, not by the student.</summary>
    public bool TimedOut { get; private set; }
    public bool AllowClose { get; set; }

    public event Action<string>? NameEntered;
    public event Action<string, string>? Answered;

    /// <summary>True when the time ran out.</summary>
    public event Action<bool>? Submitted;

    /// <summary>The teacher added time (or set a limit); null = no limit.</summary>
    public void SetTimeLeft(int? seconds)
    {
        if (_submitted) return;
        _secondsAtStart = seconds;
        _since.Reset();
        _since.Start();
        if (seconds > 60) _lastMinuteShown = false;
        if (IsLoaded) UpdateClock();
    }

    int? SecondsLeft => _secondsAtStart is { } s ? (int)Math.Max(0, Math.Ceiling(s - _since.Elapsed.TotalSeconds)) : null;

    void UpdateClock()
    {
        if (_submitted || SecondsLeft is not { } left)
        {
            _clockPanel.Visibility = Visibility.Collapsed;
            return;
        }
        if (left == 0)
        {
            Finish(timeUp: true);
            return;
        }
        // Hidden by the student: shown again once when one minute is left.
        if (left <= 60 && !_lastMinuteShown)
        {
            _lastMinuteShown = true;
            _clockHidden = false;
        }
        var t = TimeSpan.FromSeconds(left);
        _clockText.Text = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        _clockBox.Background = left <= 60 ? ClockLow : ClockNormal;
        _clockBox.Visibility = _clockHidden ? Visibility.Collapsed : Visibility.Visible;
        _clockToggle.Content = _clockHidden ? "إظهار الوقت" : "إخفاء";
        _clockPanel.Visibility = Visibility.Visible;
    }

    public void ShowScore(int score, int total)
    {
        if (_scoreText is not null) _scoreText.Text = $"نتيجتك: {score} / {total}";
    }

    // ---------------------------------------------------------------- pages

    void ShowNamePage()
    {
        _header.Text = "";
        var box = new TextBox { Text = _quiz.Name ?? "", FontSize = 28, Padding = new Thickness(8), Width = 520, Margin = new Thickness(0, 16, 0, 20) };
        var start = BigButton("ابدأ الاختبار");
        void Go()
        {
            var name = box.Text.Trim();
            if (name.Length < 2)
            {
                box.Focus();
                return;
            }
            StudentName = name;
            NameEntered?.Invoke(name);
            _index = 0;
            ShowQuestion();
        }
        start.Click += (_, _) => Go();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Go(); };

        _page.Content = Card(new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "اكتب اسمك ولقبك:", FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center },
                box,
                new TextBlock
                {
                    Text = $"عدد الأسئلة: {_quiz.Questions.Count}",
                    FontSize = 16, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 20),
                },
                start,
            },
        }, 640);
        Dispatcher.BeginInvoke(new Action(() => { box.Focus(); box.SelectAll(); }), DispatcherPriority.Input);
    }

    void ShowQuestion()
    {
        var q = _order[_index];
        _header.Text = $"السؤال {_index + 1} من {_order.Count}   •   أُجيب عن {_answers.Count}";

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = q.Text, FontSize = 26, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        if (Picture(q.Image, 320) is { } picture) body.Children.Add(picture);

        var choices = new UniformGrid { Columns = _choiceOrder[q.Id].Count > 2 ? 2 : 1, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var choice in _choiceOrder[q.Id])
        {
            bool selected = _answers.TryGetValue(q.Id, out var a) && a == choice.Id;
            var content = new StackPanel();
            if (Picture(choice.Image, 180) is { } img) content.Children.Add(img);
            if (!string.IsNullOrWhiteSpace(choice.Text))
                content.Children.Add(new TextBlock { Text = choice.Text, FontSize = 22, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
            var button = new Button
            {
                Content = content,
                Margin = new Thickness(8),
                Padding = new Thickness(14),
                MinHeight = 64,
                Background = selected ? Chosen : Brushes.White,
                BorderBrush = selected ? Accent : new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)),
                BorderThickness = new Thickness(selected ? 3 : 1),
                Cursor = Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            var id = choice.Id;
            button.Click += (_, _) => Choose(q, id);
            choices.Children.Add(button);
        }
        body.Children.Add(choices);

        // Navigation: previous / next, plus one small button per question to jump (answered ones are blue).
        var nav = new DockPanel { Margin = new Thickness(0, 24, 0, 0), LastChildFill = false };
        var prev = BigButton("السابق");
        prev.IsEnabled = _index > 0;
        prev.Click += (_, _) => { _index--; ShowQuestion(); };
        bool last = _index == _order.Count - 1;
        var next = BigButton(last ? "إنهاء الاختبار" : "التالي");
        next.Click += (_, _) =>
        {
            if (!last)
            {
                _index++;
                ShowQuestion();
            }
            else Finish();
        };
        // Right-to-left: "previous" on the right (start), "next" on the left (end).
        DockPanel.SetDock(prev, Dock.Left);
        DockPanel.SetDock(next, Dock.Right);
        nav.Children.Add(prev);
        nav.Children.Add(next);
        body.Children.Add(nav);

        var jump = new WrapPanel { Margin = new Thickness(0, 18, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < _order.Count; i++)
        {
            int target = i;
            bool answered = _answers.ContainsKey(_order[i].Id);
            var b = new Button
            {
                Content = (i + 1).ToString(),
                Width = 38, Height = 38, Margin = new Thickness(3), FontSize = 14,
                Background = answered ? Accent : Brushes.White,
                Foreground = answered ? Brushes.White : Brushes.Black,
                BorderThickness = new Thickness(i == _index ? 3 : 1),
                BorderBrush = i == _index ? Brushes.Orange : Brushes.Gray,
            };
            b.Click += (_, _) => { _index = target; ShowQuestion(); };
            jump.Children.Add(b);
        }
        body.Children.Add(jump);
        _page.Content = Card(body, 1100);
    }

    void Choose(QuizQuestionPayload q, string answerId)
    {
        _answers[q.Id] = answerId;
        Answered?.Invoke(q.Id, answerId);
        ShowQuestion();
    }

    void Finish(bool timeUp = false)
    {
        if (_submitted) return;
        int missing = _order.Count - _answers.Count;
        if (missing > 0 && !timeUp)
        {
            var text = $"لم تُجب عن {missing} سؤال. هل تريد إنهاء الاختبار؟";
            _asking = true;
            var answer = MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            _asking = false;
            if (_submitted || answer != MessageBoxResult.Yes) return; // _submitted: the time ran out meanwhile
        }
        _submitted = true;
        TimedOut = timeUp;
        _clock.Stop();
        _clockPanel.Visibility = Visibility.Collapsed;
        Submitted?.Invoke(timeUp);
        _header.Text = "";
        _scoreText = new TextBlock { FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 24) };
        var close = BigButton("إغلاق");
        close.Click += (_, _) => { AllowClose = true; Close(); };
        _page.Content = Card(new StackPanel
        {
            Children =
            {
                new TextBlock
                {
                    Text = "انتهى الوقت", FontSize = 34, FontWeight = FontWeights.Bold, Foreground = ClockLow,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8),
                    Visibility = timeUp ? Visibility.Visible : Visibility.Collapsed,
                },
                new TextBlock { Text = "تم إرسال إجاباتك إلى الأستاذ", FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center },
                _scoreText,
                close,
            },
        }, 640);
    }

    // ---------------------------------------------------------------- helpers

    static UIElement Docked(UIElement e, Dock dock)
    {
        DockPanel.SetDock(e, dock);
        return e;
    }

    static Border Card(UIElement content, double maxWidth) => new()
    {
        Background = Brushes.White,
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(32),
        MaxWidth = maxWidth, // stretched up to this width, centred beyond it
        Child = content,
    };

    static Button BigButton(string text) => new()
    {
        Content = text,
        FontSize = 20,
        Padding = new Thickness(28, 10, 28, 10),
        MinWidth = 160,
        HorizontalAlignment = HorizontalAlignment.Center,
        Cursor = Cursors.Hand,
    };

    static Image? Picture(string? base64, double maxHeight)
    {
        if (string.IsNullOrEmpty(base64)) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
            img.EndInit();
            img.Freeze();
            return new Image { Source = img, MaxHeight = maxHeight, Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 8), FlowDirection = FlowDirection.LeftToRight };
        }
        catch (Exception ex)
        {
            Log.Error("Quiz picture could not be shown", ex);
            return null;
        }
    }

    // ---------------------------------------------------------------- stays on top until submitted

    IntPtr Handle => new WindowInteropHelper(this).Handle;

    void Reassert()
    {
        var h = Handle;
        if (h == IntPtr.Zero) return;
        Native.SetWindowPos(h, Native.HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
            Native.SWP_SHOWWINDOW | Native.SWP_NOACTIVATE);
    }

    void KeepInFront()
    {
        if (_submitted || _asking || !IsVisible) return; // the "finish?" message box must stay usable
        Reassert();
        var fg = Native.GetForegroundWindow();
        if (fg != Handle) Native.ForceForeground(Handle);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose) e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _topmost.Stop();
        _clock.Stop();
        base.OnClosed(e);
    }
}
