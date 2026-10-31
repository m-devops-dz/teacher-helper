using System.ComponentModel;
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

        SourceInitialized += (_, _) => Reassert();
        _topmost.Tick += (_, _) => KeepInFront();
        Loaded += (_, _) => _topmost.Start();
        ShowNamePage();
    }

    public string QuizId => _quiz.QuizId;
    public string? StudentName { get; private set; }
    public IReadOnlyDictionary<string, string> Answers => _answers;
    public bool IsSubmitted => _submitted;
    public bool AllowClose { get; set; }

    public event Action<string>? NameEntered;
    public event Action<string, string>? Answered;
    public event Action? Submitted;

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

    void Finish()
    {
        int missing = _order.Count - _answers.Count;
        if (missing > 0)
        {
            var text = $"لم تُجب عن {missing} سؤال. هل تريد إنهاء الاختبار؟";
            _asking = true;
            var answer = MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            _asking = false;
            if (answer != MessageBoxResult.Yes) return;
        }
        _submitted = true;
        Submitted?.Invoke();
        _header.Text = "";
        _scoreText = new TextBlock { FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 24) };
        var close = BigButton("إغلاق");
        close.Click += (_, _) => { AllowClose = true; Close(); };
        _page.Content = Card(new StackPanel
        {
            Children =
            {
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
        base.OnClosed(e);
    }
}
