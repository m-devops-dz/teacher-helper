using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using TeacherHelper.Shared;
using Image = System.Windows.Controls.Image;
using Path = System.Windows.Shapes.Path;
using Rect = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Student;

/// <summary>
/// Full-screen quiz: the student types their name, then answers the questions (in a random order, different on
/// each PC). Every choice goes to the teacher at once, so the teacher sees the answers live and nothing is lost
/// if the PC reboots (the teacher resends the quiz with the answers already given). The teacher sets the text size
/// (smaller = harder to read from the next seat) and can change it during the quiz.
/// </summary>
sealed partial class QuizWindow : Window
{
    static readonly Color AccentColor = Color.FromRgb(0x1E, 0x5A, 0xA8);
    static readonly Brush Accent = Frozen(AccentColor);
    static readonly Brush AccentSoft = Frozen(Color.FromRgb(0xE6, 0xEF, 0xFC));
    static readonly Brush Ink = Frozen(Color.FromRgb(0x1F, 0x29, 0x37));
    static readonly Brush Muted = Frozen(Color.FromRgb(0x6B, 0x72, 0x80));
    static readonly Brush Line = Frozen(Color.FromRgb(0xD5, 0xDB, 0xE5));
    static readonly Brush Tile = Frozen(Color.FromRgb(0xF4, 0xF7, 0xFB));
    static readonly Brush Green = Frozen(Color.FromRgb(0x2E, 0x9E, 0x62));
    static readonly Brush Amber = Frozen(Color.FromRgb(0xB4, 0x6B, 0x08));
    static readonly Brush AmberSoft = Frozen(Color.FromRgb(0xFD, 0xF0, 0xD9));
    static readonly Brush Current = Frozen(Color.FromRgb(0xF5, 0x9E, 0x0B));
    static readonly Brush ClockNormal = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    static readonly Brush ClockLow = Frozen(Color.FromRgb(0xD9, 0x53, 0x4F));

    /// <summary>Answer letters: with the answers shuffled, the same answer has another letter on the next PC.</summary>
    static string[] Letters => new[] { L.T("أ"), L.T("ب"), L.T("ج"), L.T("د"), L.T("هـ"), L.T("و"), L.T("ز"), L.T("ح") };

    readonly QuizStartPayload _quiz;
    readonly List<QuizQuestionPayload> _order;
    readonly Dictionary<string, List<string>> _answers = new();
    readonly Dictionary<string, List<QuizAnswerChoice>> _choiceOrder = new();
    readonly Rect _bounds;

    /// <summary>
    /// The teacher's preview (this file is compiled into the teacher program too): an ordinary window over the editor,
    /// nothing sent, not kept in front.
    /// </summary>
    readonly bool _preview;
    readonly DispatcherTimer _topmost = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly ContentControl _page = new() { IsTabStop = false, Focusable = false };
    readonly ScrollViewer _scroll;
    readonly TextBlock _header = new() { FontSize = 17, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.95 };
    readonly ColumnDefinition _done = new() { Width = new GridLength(0, GridUnitType.Star) };
    readonly ColumnDefinition _left = new() { Width = new GridLength(1, GridUnitType.Star) };
    int _index;
    bool _submitted, _asking;
    double _scale = 1;

    /// <summary>Draws the current page again (text size changed); the name being typed and the score are kept.</summary>
    Action? _redraw;
    string _typedName;
    string? _score;

    // Time limit: counted with a stopwatch (changing the PC clock changes nothing). Null = no limit.
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Stopwatch _since = new();
    int? _secondsAtStart;
    readonly Border _clockBox = new() { Background = ClockNormal, CornerRadius = new CornerRadius(20), Padding = new Thickness(16, 5, 16, 5) };
    readonly TextBlock _clockText = new() { FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Brushes.White, FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _clockToggle;
    readonly StackPanel _clockPanel = new() { Orientation = Orientation.Horizontal, MinHeight = 40, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
    bool _clockHidden, _lastMinuteShown;

    /// <summary>Name typed, waiting for the teacher to start (<see cref="QuizStartPayload.Waiting"/>).</summary>
    bool _waiting, _onWaitPage;

    /// <param name="nameDone">
    /// The same quiz sent again while the student had already typed the name: straight to the questions (or the
    /// waiting page), not back to the name page.
    /// </param>
    public QuizWindow(QuizStartPayload quiz, bool nameDone = false, bool preview = false)
    {
        _preview = preview;
        var area = SystemParameters.WorkArea;
        _bounds = preview
            ? new Rect(0, 0, (int)Math.Min(1280, area.Width * 0.92), (int)Math.Min(860, area.Height * 0.92))
            : Screen.PrimaryScreen.Bounds;
        _quiz = quiz;
        _waiting = quiz.Waiting;
        _typedName = quiz.Name ?? "";
        if (quiz.Selections is { Count: > 0 } selections)
        {
            foreach (var s in selections.Where(s => s.Value is { Count: > 0 })) _answers[s.Key] = new List<string>(s.Value);
        }
        else
        {
            foreach (var a in quiz.Answers ?? new Dictionary<string, string>()) _answers[a.Key] = new List<string> { a.Value };
        }
        var random = new Random();
        _order = quiz.ShuffleQuestions ? quiz.Questions.OrderBy(_ => random.Next()).ToList() : quiz.Questions.ToList();
        foreach (var q in quiz.Questions)
            _choiceOrder[q.Id] = quiz.ShuffleAnswers && string.IsNullOrEmpty(q.Kind) ? q.Answers.OrderBy(_ => random.Next()).ToList() : q.Answers.ToList(); // order / gaps: mixed by the teacher
        SetScale(quiz.FontPercent);

        Title = preview ? L.T("معاينة: كما يراه التلميذ — ") + quiz.Title : quiz.Title;
        if (preview)
        {
            AllowClose = true;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
        }
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        Foreground = Ink;
        Background = new LinearGradientBrush(Color.FromRgb(0xF0, 0xF4, 0xFA), Color.FromRgb(0xE1, 0xE8, 0xF2), 90);
        if (!preview)
        {
            Left = _bounds.X;
            Top = _bounds.Y;
        }
        Width = _bounds.Width;
        Height = _bounds.Height;

        // --- top bar: title and class at the start, progress in the middle, time left at the end
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = quiz.Title, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
        var where = Describe();
        if (where.Length > 0)
            titles.Children.Add(new TextBlock { Text = where, FontSize = 14, Foreground = Brushes.White, Opacity = 0.85, Margin = new Thickness(0, 2, 0, 0) });
        titles.MaxWidth = Math.Max(300, _bounds.Width * 0.38);
        var bar = new Border
        {
            Background = new LinearGradientBrush(AccentColor, Color.FromRgb(0x2F, 0x80, 0xD6), 0),
            Padding = new Thickness(28, 12, 28, 12),
            Child = new DockPanel
            {
                Children =
                {
                    Docked(titles, Dock.Left),
                    Docked(_clockPanel, Dock.Right),
                    _header,
                },
            },
        };
        // Answered / not yet, as a thin strip under the bar
        var progress = new Grid { Height = 5, Background = Frozen(Color.FromRgb(0xC9, 0xD8, 0xEE)) };
        progress.ColumnDefinitions.Add(_done);
        progress.ColumnDefinitions.Add(_left);
        progress.Children.Add(new Border { Background = Green });

        _scroll = new ScrollViewer
        {
            Focusable = false, // Tab goes straight to the answers
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _page,
            Padding = new Thickness(32, 24, 32, 24),
        };
        var root = new DockPanel();
        root.Children.Add(Docked(bar, Dock.Top));
        root.Children.Add(Docked(progress, Dock.Top));
        root.Children.Add(_scroll);
        Content = root;

        _clockToggle = Flat(new TextBlock { FontSize = 13, Foreground = Brushes.White }, Brushes.Transparent, Frozen(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), 1, 14, new Thickness(12, 4, 12, 4));
        _clockToggle.Focusable = false;
        _clockToggle.Margin = new Thickness(0, 0, 10, 0);
        _clockToggle.VerticalAlignment = VerticalAlignment.Center;
        _clockBox.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = L.T("الوقت المتبقي"), FontSize = 15, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) },
                _clockText,
            },
        };
        // RTL: the toggle sits between the progress and the clock, the clock at the very end.
        _clockPanel.Children.Add(_clockToggle);
        _clockPanel.Children.Add(_clockBox);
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
            if (!_preview) _topmost.Start();
            _clock.Start();
            UpdateClock(); // time already over (PC rebooted after the end): hands in at once
        };
        if (nameDone && _typedName.Trim().Length >= 2)
        {
            StudentName = _typedName.Trim();
            if (_waiting) ShowWaitPage();
            else ShowQuestion(top: true);
        }
        else ShowNamePage();
    }

    /// <summary>Typing names, the teacher has not started the quiz yet.</summary>
    public bool Waiting => _waiting;

    /// <summary>The teacher starts the quiz: the clock runs from now; a student who is waiting sees the first question.</summary>
    public void Begin(int? secondsLeft)
    {
        if (!_waiting || _submitted) return;
        _waiting = false;
        SetTimeLeft(secondsLeft);
        if (_onWaitPage)
        {
            _index = 0;
            ShowQuestion(top: true);
            Native.ForceForeground(Handle);
        }
    }

    public string QuizId => _quiz.QuizId;

    /// <summary>Preview: straight to that question (the name page is skipped).</summary>
    public void ShowAt(string questionId)
    {
        int i = _order.FindIndex(q => q.Id == questionId);
        if (i < 0) return;
        _index = i;
        ShowQuestion(top: true);
    }
    public string? StudentName { get; private set; }

    /// <summary>The question on the screen ("" = none).</summary>
    public string CurrentQuestionId { get; private set; } = "";

    /// <summary>Raised when the student moves to another question (or leaves them: "").</summary>
    public event Action<string>? Viewing;

    void SetCurrent(string questionId)
    {
        if (CurrentQuestionId == questionId) return;
        CurrentQuestionId = questionId;
        Viewing?.Invoke(questionId);
    }

    /// <summary>Question id → the answers ticked (questions without any are left out).</summary>
    public IReadOnlyDictionary<string, List<string>> Answers => _answers;
    public bool IsSubmitted => _submitted;

    /// <summary>Handed in by the end of the time, not by the student.</summary>
    public bool TimedOut { get; private set; }
    public bool AllowClose { get; set; }

    public event Action<string>? NameEntered;

    /// <summary>Question id, and every answer ticked now for it (empty: all unticked).</summary>
    public event Action<string, List<string>>? Answered;

    /// <summary>True when the time ran out.</summary>
    public event Action<bool>? Submitted;

    string Describe()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_quiz.Kind)) parts.Add(_quiz.Kind);
        if (!string.IsNullOrWhiteSpace(_quiz.ClassName)) parts.Add(L.T("القسم ") + _quiz.ClassName);
        if (!string.IsNullOrWhiteSpace(_quiz.Group)) parts.Add(L.T("الفوج ") + _quiz.Group);
        return string.Join("   •   ", parts);
    }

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

    /// <summary>Text size from the teacher, in percent of the normal size.</summary>
    public void SetFontPercent(int percent)
    {
        SetScale(percent);
        _redraw?.Invoke();
    }

    void SetScale(int percent) => _scale = percent <= 0 ? 1 : Math.Max(0.5, Math.Min(1.6, percent / 100.0));

    /// <summary>A font size at the teacher's text size.</summary>
    double F(double size) => Math.Round(size * _scale, 1);

    /// <summary>Null = no time limit.</summary>
    public int? SecondsLeft => _secondsAtStart is { } s ? (int)Math.Max(0, Math.Ceiling(s - _since.Elapsed.TotalSeconds)) : null;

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
        ((TextBlock)_clockToggle.Content).Text = _clockHidden ? L.T("إظهار الوقت") : L.T("إخفاء");
        _clockPanel.Visibility = Visibility.Visible;
    }

    /// <summary>Points obtained (halves possible) out of the quiz total.</summary>
    public void ShowScore(double points, double outOf)
    {
        // Left-to-right marks: in Arabic text "2.5 / 3" would read "3 / 2.5" (WPF ignores the embedding characters).
        _score = L.T("نتيجتك: \u200E") + Number(points) + " / " + Number(outOf) + "\u200E";
        if (_submitted) _redraw?.Invoke();
    }

    static string Number(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.CurrentCulture);

    void UpdateProgress()
    {
        int answered = _order.Count(q => _answers.ContainsKey(q.Id));
        _done.Width = new GridLength(answered, GridUnitType.Star);
        _left.Width = new GridLength(_order.Count - answered, GridUnitType.Star);
    }

    // ---------------------------------------------------------------- pages

    void ShowNamePage()
    {
        SetCurrent("");
        _onWaitPage = false;
        _redraw = ShowNamePage;
        _header.Text = "";
        UpdateProgress();
        var body = new StackPanel();

        if (!string.IsNullOrWhiteSpace(_quiz.Kind))
            body.Children.Add(Chip(_quiz.Kind, AccentSoft, Accent, F(18), center: true));
        body.Children.Add(new TextBlock
        {
            Text = _quiz.Title, FontSize = F(32), FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 12, 0, 4),
        });
        var place = new List<string>();
        if (!string.IsNullOrWhiteSpace(_quiz.ClassName)) place.Add(L.T("القسم: ") + _quiz.ClassName);
        if (!string.IsNullOrWhiteSpace(_quiz.Group)) place.Add(L.T("الفوج: ") + _quiz.Group);
        if (place.Count > 0)
            body.Children.Add(new TextBlock { Text = string.Join("     ", place), FontSize = F(18), Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center });

        // Questions, points, time
        var stats = new UniformGrid { Rows = 1, Margin = new Thickness(0, 22, 0, 22) };
        stats.Children.Add(Stat(_quiz.Questions.Count.ToString(), L.T("سؤال")));
        stats.Children.Add(Stat(Number(_quiz.Questions.Sum(q => q.Points)), L.T("نقطة")));
        var limit = _waiting ? _quiz.Duration : SecondsLeft;
        stats.Children.Add(limit is { } s ? Stat(((s + 59) / 60).ToString(), L.T("دقيقة")) : Stat("—", L.T("بدون وقت محدد")));
        body.Children.Add(stats);

        void Accept(string name)
        {
            StudentName = name;
            _typedName = name;
            NameEntered?.Invoke(name);
            _index = 0;
            if (_waiting) ShowWaitPage();
            else ShowQuestion(top: true);
        }
        var roster = (_quiz.Roster ?? new List<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        Action focus = roster.Count > 0 ? RosterInput(body, roster, Accept) : TypedNameInput(body, Accept);

        if (_quiz.Questions.Any(q => q.Multiple))
            body.Children.Add(new TextBlock
            {
                Text = L.T("بعض الأسئلة تقبل أكثر من إجابة صحيحة: ستجد ذلك مكتوباً فوق السؤال."),
                FontSize = F(15), Foreground = Amber, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 16, 0, 0),
            });

        _page.Content = Card(body, 700);
        Dispatcher.BeginInvoke(focus, DispatcherPriority.Input);
    }

    /// <summary>The name typed freely (no class list). Returns what to focus.</summary>
    Action TypedNameInput(StackPanel body, Action<string> accept)
    {
        body.Children.Add(new TextBlock { Text = L.T("اكتب اسمك ولقبك:"), FontSize = F(21), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        var box = NameBox(out var frame);
        body.Children.Add(frame);
        var start = StartButton();
        void Go()
        {
            var name = box.Text.Trim();
            if (name.Length < 2)
            {
                frame.BorderBrush = ClockLow;
                box.Focus();
                return;
            }
            accept(name);
        }
        start.Click += (_, _) => Go();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Go(); };
        body.Children.Add(start);
        return () => { box.Focus(); box.CaretIndex = box.Text.Length; };
    }

    TextBox NameBox(out Border frame)
    {
        var box = new TextBox
        {
            Text = _typedName, FontSize = F(26), BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Padding = new Thickness(6, 4, 6, 4), Foreground = Ink,
        };
        var border = new Border { BorderBrush = Line, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(12), Padding = new Thickness(6), Background = Brushes.White, Child = box };
        box.GotKeyboardFocus += (_, _) => border.BorderBrush = Accent;
        box.LostKeyboardFocus += (_, _) => border.BorderBrush = Line;
        box.TextChanged += (_, _) => _typedName = box.Text;
        frame = border;
        return box;
    }

    Button StartButton()
    {
        var start = Primary(L.T("ابدأ الاختبار"));
        start.HorizontalAlignment = HorizontalAlignment.Stretch;
        start.Margin = new Thickness(0, 20, 0, 0);
        return start;
    }

    /// <summary>
    /// The class list from the teacher: the student types the first letters and picks among the names that match,
    /// or (<see cref="QuizStartPayload.RosterPickOnly"/>) picks from the whole list. A name not in the list only when
    /// the teacher allows it. The lists are inline, not drop-downs: this window is put back on top every second and
    /// would cover a drop-down. Returns what to focus.
    /// </summary>
    Action RosterInput(StackPanel body, List<string> roster, Action<string> accept)
    {
        bool others = _quiz.RosterOthers;
        var error = new TextBlock { FontSize = F(16), Foreground = ClockLow, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        void Fail(string text)
        {
            error.Text = text;
            error.Visibility = Visibility.Visible;
        }
        string? InList(string name) => roster.FirstOrDefault(n => QuizNames.Same(n, name));

        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 7, 12, 7)));
        itemStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
        var list = new ListBox
        {
            FontSize = F(22), BorderBrush = Line, BorderThickness = new Thickness(2), Background = Brushes.White, Foreground = Ink,
            ItemContainerStyle = itemStyle, MaxHeight = F(22) * 2.05 * 6, Margin = new Thickness(0, 6, 0, 0),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var start = StartButton();

        if (_quiz.RosterPickOnly)
        {
            body.Children.Add(new TextBlock { Text = L.T("اختر اسمك من القائمة:"), FontSize = F(21), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
            body.Children.Add(new TextBlock { Text = L.T("اكتب أول حرف من لقبك للوصول إليه بسرعة."), FontSize = F(15), Foreground = Muted });
            list.IsTextSearchEnabled = true;
            list.MaxHeight = F(22) * 2.05 * 4.5; // half a row shows there is more below
            foreach (var n in roster) list.Items.Add(n);
            list.SelectedItem = InList(_typedName);
            body.Children.Add(list);

            TextBox? box = null;
            if (others)
            {
                // A link, not a big button: the page must fit a 768-px high screen with the list and the start button.
                var notHere = new TextBlock
                {
                    Text = L.T("اسمي غير موجود في القائمة"), FontSize = F(16), Foreground = Accent, Cursor = Cursors.Hand,
                    TextDecorations = TextDecorations.Underline, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                };
                bool typed = _typedName.Trim().Length > 0 && InList(_typedName) is null;
                var typedBox = NameBox(out var frame);
                box = typedBox;
                if (!typed) typedBox.Text = "";
                var typedPanel = new StackPanel { Visibility = typed ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
                typedPanel.Children.Add(new TextBlock { Text = L.T("اكتب اسمك ولقبك:"), FontSize = F(19), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
                typedPanel.Children.Add(frame);
                notHere.MouseLeftButtonUp += (_, _) =>
                {
                    typedPanel.Visibility = Visibility.Visible;
                    notHere.Visibility = Visibility.Collapsed;
                    list.SelectedItem = null;
                    typedBox.Focus();
                };
                if (typed) notHere.Visibility = Visibility.Collapsed;
                typedBox.GotKeyboardFocus += (_, _) => list.SelectedItem = null;
                list.SelectionChanged += (_, _) => { if (list.SelectedItem is not null) typedBox.Text = ""; };
                body.Children.Add(notHere);
                body.Children.Add(typedPanel);
            }
            void GoPicked()
            {
                error.Visibility = Visibility.Collapsed;
                if (list.SelectedItem is string picked)
                {
                    accept(picked);
                    return;
                }
                var name = box?.Text.Trim() ?? "";
                if (box is not null && name.Length >= 2)
                {
                    accept(InList(name) ?? name);
                    return;
                }
                Fail(L.T("اضغط على اسمك في القائمة ثم «ابدأ الاختبار»."));
            }
            start.Click += (_, _) => GoPicked();
            list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is not null) GoPicked(); };
            list.KeyDown += (_, e) => { if (e.Key == Key.Enter) GoPicked(); };
            if (box is not null) box.KeyDown += (_, e) => { if (e.Key == Key.Enter) GoPicked(); };
            body.Children.Add(error);
            body.Children.Add(start);
            return () =>
            {
                if (box is not null && box.IsVisible) box.Focus();
                else
                {
                    list.Focus();
                    if (list.SelectedItem is { } sel) list.ScrollIntoView(sel);
                }
            };
        }

        // Type the first letters, pick among the names that match
        body.Children.Add(new TextBlock { Text = L.T("اكتب أول حروف اسمك أو لقبك، ثم اختر اسمك:"), FontSize = F(21), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        var nameBox = NameBox(out var nameFrame);
        body.Children.Add(nameFrame);
        list.Visibility = Visibility.Collapsed;
        body.Children.Add(list);
        bool filling = false;
        void Filter()
        {
            if (filling) return;
            error.Visibility = Visibility.Collapsed;
            var text = nameBox.Text.Trim();
            list.Items.Clear();
            if (text.Length == 0 || InList(text) is not null)
            {
                list.Visibility = Visibility.Collapsed;
                return;
            }
            foreach (var n in roster.Where(n => QuizNames.Matches(n, text))) list.Items.Add(n);
            list.Visibility = list.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (list.Items.Count == 1) list.SelectedIndex = 0;
            if (list.Items.Count == 0)
                Fail(others ? L.T("لا يوجد اسم يبدأ بهذه الحروف. تأكد من الكتابة، أو اكتب اسمك ولقبك كاملين.") : L.T("لا يوجد اسم يبدأ بهذه الحروف. تأكد من الكتابة."));
        }
        void Pick(string name)
        {
            filling = true;
            nameBox.Text = name;
            nameBox.CaretIndex = name.Length;
            filling = false;
            list.Items.Clear();
            list.Visibility = Visibility.Collapsed;
            error.Visibility = Visibility.Collapsed;
            nameFrame.BorderBrush = Accent;
            nameBox.Focus();
        }
        void Go()
        {
            error.Visibility = Visibility.Collapsed;
            if (list.IsVisible && list.SelectedItem is string sel)
            {
                Pick(sel);
                accept(sel);
                return;
            }
            var name = nameBox.Text.Trim();
            if (InList(name) is { } known)
            {
                accept(known);
                return;
            }
            if (others && name.Length >= 2)
            {
                accept(name);
                return;
            }
            nameFrame.BorderBrush = ClockLow;
            Fail(list.Items.Count > 0 ? L.T("اضغط على اسمك في القائمة.") : L.T("اكتب أول حروف اسمك ثم اختره من القائمة. إذا لم تجده فنادِ الأستاذ."));
            nameBox.Focus();
        }
        nameBox.TextChanged += (_, _) => Filter();
        nameBox.PreviewKeyDown += (_, e) =>
        {
            if (!list.IsVisible || list.Items.Count == 0) return;
            if (e.Key == Key.Down || e.Key == Key.Up)
            {
                int i = list.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, i));
                list.ScrollIntoView(list.SelectedItem);
                e.Handled = true;
            }
        };
        nameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) Go(); };
        list.PreviewMouseLeftButtonUp += (_, _) => { if (list.SelectedItem is string n) Pick(n); };
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter && list.SelectedItem is string n) { Pick(n); e.Handled = true; } };
        start.Click += (_, _) => Go();
        body.Children.Add(error);
        body.Children.Add(start);
        Filter();
        return () => { nameBox.Focus(); nameBox.CaretIndex = nameBox.Text.Length; };
    }

    /// <summary>Name sent; the questions come when the teacher starts the quiz for the whole class.</summary>
    void ShowWaitPage()
    {
        SetCurrent("");
        _onWaitPage = true;
        _redraw = ShowWaitPage;
        _header.Text = "";
        UpdateProgress();
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = _quiz.Title, FontSize = F(28), FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 18),
        });
        body.Children.Add(new TextBlock
        {
            Text = StudentName ?? "", FontSize = F(24), FontWeight = FontWeights.SemiBold, Foreground = Accent,
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(new TextBlock
        {
            Text = L.T("انتظر، سيبدأ الأستاذ الاختبار بعد قليل..."), FontSize = F(22), Foreground = Muted,
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 18, 0, 6),
        });
        var limit = _quiz.Duration;
        body.Children.Add(new TextBlock
        {
            Text = L.T("{0} سؤال", _order.Count) + (limit is { } s ? L.T(" — {0} دقيقة تبدأ عند انطلاق الاختبار", (s + 59) / 60) : ""),
            FontSize = F(16), Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        var edit = Secondary(L.T("تعديل الاسم"));
        edit.Margin = new Thickness(0, 24, 0, 0);
        edit.Click += (_, _) => ShowNamePage();
        body.Children.Add(edit);
        _page.Content = Card(body, 700);
    }

    /// <summary>Direction of a question: from its text, else from its first answer with text.</summary>
    internal static FlowDirection QuestionFlow(QuizQuestionPayload q) =>
        L.FlowOf(!string.IsNullOrWhiteSpace(q.Text) ? q.Text : q.Answers.Select(c => c.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)));

    void ShowQuestion(bool top = false)
    {
        _onWaitPage = false;
        _redraw = () => ShowQuestion();
        var q = _order[_index];
        SetCurrent(q.Id);
        int answered = _order.Count(x => _answers.ContainsKey(x.Id));
        _header.Text = L.T("السؤال {0} من {1}", _index + 1, _order.Count);
        UpdateProgress();
        _answers.TryGetValue(q.Id, out var ticked);

        var body = new StackPanel();
        var tags = new WrapPanel();
        tags.Children.Add(Chip(L.T("السؤال {0}", _index + 1), Accent, Brushes.White, F(15)));
        tags.Children.Add(Chip(Number(q.Points) + (q.Points == 1 ? L.T(" نقطة") : L.T(" ن")), Tile, Muted, F(15)));
        bool choice = string.IsNullOrEmpty(q.Kind);
        if (q.Multiple && choice) tags.Children.Add(Chip(L.T("اختر كل الإجابات الصحيحة"), AmberSoft, Amber, F(15)));
        if (q.Kind == QuizKinds.Order) tags.Children.Add(Chip(L.T("رتّب بالسحب أو بالأسهم"), AmberSoft, Amber, F(15)));
        if (q.Kind == QuizKinds.Gaps) tags.Children.Add(Chip(L.T("اسحب كل بطاقة إلى مكانها"), AmberSoft, Amber, F(15)));
        body.Children.Add(tags);
        if (q.Kind == QuizKinds.Gaps) body.Children.Add(GapsBody(q)); // the text and picture hold the gaps
        else
        {
            body.Children.Add(new TextBlock { Text = q.Text, FontSize = F(26), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 12), LineHeight = F(26) * 1.45 });
            if (Picture(q.Image, 320) is { } picture) body.Children.Add(picture);
        }

        if (q.Kind == QuizKinds.Order) body.Children.Add(OrderBody(q));
        else if (choice)
        {
            var choices = new UniformGrid { Columns = _choiceOrder[q.Id].Count > 2 ? 2 : 1, Margin = new Thickness(-8, 8, -8, 0) };
            var order = _choiceOrder[q.Id];
            for (int i = 0; i < order.Count; i++)
            {
                var c = order[i];
                bool selected = ticked is not null && ticked.Contains(c.Id);
                var id = c.Id;
                var button = AnswerButton(i < Letters.Length ? Letters[i] : (i + 1).ToString(), c, selected, q.Multiple);
                button.Click += (_, _) => Choose(q, id);
                choices.Children.Add(button);
            }
            body.Children.Add(choices);
        }
        // The question and its answers read in the quiz's own direction (an Arabic quiz in a French program, a
        // French lesson in the Arabic one); the tags above and the buttons below follow the program.
        var contentFlow = QuestionFlow(q);
        // Not the picture: right to left would mirror it.
        foreach (UIElement part in body.Children.Cast<UIElement>().Skip(1))
            if (part is FrameworkElement fe and not Image) fe.FlowDirection = contentFlow;

        // Navigation: previous / next, plus one small button per question to jump (answered ones are blue).
        var nav = new DockPanel { Margin = new Thickness(0, 28, 0, 0), LastChildFill = true };
        var prev = Secondary(L.T("السابق"));
        prev.IsEnabled = _index > 0;
        prev.Click += (_, _) => { _index--; ShowQuestion(top: true); };
        bool last = _index == _order.Count - 1;
        var next = last ? Big(L.T("إنهاء الاختبار"), Green, Green, Brushes.White) : Primary(L.T("التالي"));
        next.Click += (_, _) =>
        {
            if (!last)
            {
                _index++;
                ShowQuestion(top: true);
            }
            else Finish();
        };
        // Right-to-left: "previous" on the right (start), "next" on the left (end).
        nav.Children.Add(Docked(prev, Dock.Left));
        nav.Children.Add(Docked(next, Dock.Right));
        nav.Children.Add(new TextBlock
        {
            Text = L.T("أجبت عن {0} من {1}", answered, _order.Count), FontSize = F(16), Foreground = Muted,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        body.Children.Add(nav);

        var jump = new WrapPanel { Margin = new Thickness(0, 22, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < _order.Count; i++)
        {
            int target = i;
            bool done = _answers.ContainsKey(_order[i].Id);
            var b = Flat(new TextBlock { Text = (i + 1).ToString(), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = done ? Brushes.White : Ink },
                done ? Accent : Brushes.White, i == _index ? Current : done ? Accent : Line, i == _index ? 3 : 1.5, 19, new Thickness(0));
            b.Width = 38;
            b.Height = 38;
            b.Margin = new Thickness(3);
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.VerticalContentAlignment = VerticalAlignment.Center;
            b.Click += (_, _) => { _index = target; ShowQuestion(top: true); };
            jump.Children.Add(b);
        }
        body.Children.Add(jump);
        _page.Content = Card(body, 1100);
        if (top) _scroll.ScrollToTop();
    }

    /// <summary>A letter badge (a round one, or a square tick box when several answers can be ticked) and the answer.</summary>
    Button AnswerButton(string letter, QuizAnswerChoice choice, bool selected, bool multiple)
    {
        double size = Math.Max(30, F(40));
        UIElement mark = selected && multiple
            ? new Path
            {
                Data = Geometry.Parse("M0,6 L5,11 L14,1"), Stroke = Brushes.White, StrokeThickness = 3,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Width = 16, Height = 13, Stretch = Stretch.Uniform, FlowDirection = FlowDirection.LeftToRight,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            }
            : new TextBlock
            {
                Text = letter, FontSize = F(19), FontWeight = FontWeights.Bold, Foreground = selected ? Brushes.White : Accent,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 2),
            };
        var badge = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(multiple ? 8 : size / 2),
            Background = selected ? Accent : multiple ? Brushes.White : AccentSoft,
            BorderBrush = selected ? Accent : multiple ? Line : AccentSoft, BorderThickness = new Thickness(2),
            Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, Child = mark,
        };
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (Picture(choice.Image, 180) is { } img) content.Children.Add(img);
        if (!string.IsNullOrWhiteSpace(choice.Text))
            content.Children.Add(new TextBlock { Text = choice.Text, FontSize = F(21), TextWrapping = TextWrapping.Wrap, Foreground = Ink });
        var row = new DockPanel();
        row.Children.Add(Docked(badge, Dock.Left));
        row.Children.Add(content);

        var button = Flat(row, selected ? AccentSoft : Brushes.White, selected ? Accent : Line, 2, 16, new Thickness(16, 14, 18, 14));
        button.Margin = new Thickness(8);
        button.MinHeight = 72;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        return button;
    }

    void Choose(QuizQuestionPayload q, string answerId)
    {
        _answers.TryGetValue(q.Id, out var now);
        List<string> ticked;
        if (q.Multiple)
        {
            ticked = now is null ? new List<string>() : new List<string>(now);
            if (!ticked.Remove(answerId)) ticked.Add(answerId);
        }
        else
        {
            if (now is { Count: 1 } && now[0] == answerId) return;
            ticked = new List<string> { answerId };
        }
        if (ticked.Count == 0) _answers.Remove(q.Id);
        else _answers[q.Id] = ticked;
        Answered?.Invoke(q.Id, new List<string>(ticked));
        ShowQuestion();
    }

    void Finish(bool timeUp = false)
    {
        if (_submitted) return;
        int missing = _order.Count(q => !_answers.ContainsKey(q.Id));
        if (missing > 0 && !timeUp)
        {
            var text = L.T("لم تُجب عن {0} سؤال. هل تريد إنهاء الاختبار؟", missing);
            _asking = true;
            var answer = MsgBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            _asking = false;
            if (_submitted || answer != MessageBoxResult.Yes) return; // _submitted: the time ran out meanwhile
        }
        _submitted = true;
        TimedOut = timeUp;
        _clock.Stop();
        _clockPanel.Visibility = Visibility.Collapsed;
        Submitted?.Invoke(timeUp);
        ShowDonePage();
    }

    void ShowDonePage()
    {
        SetCurrent("");
        _onWaitPage = false;
        _redraw = ShowDonePage;
        _header.Text = "";
        var circle = new Border
        {
            Width = 96, Height = 96, CornerRadius = new CornerRadius(48), Background = TimedOut ? ClockLow : Green,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 18),
            Child = new Path
            {
                Data = Geometry.Parse("M0,6 L5,11 L14,1"), Stroke = Brushes.White, StrokeThickness = 4,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Width = 44, Height = 36, Stretch = Stretch.Uniform, FlowDirection = FlowDirection.LeftToRight,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var close = Secondary(L.T("إغلاق"));
        close.Margin = new Thickness(0, 8, 0, 0);
        close.Click += (_, _) => { AllowClose = true; Close(); };
        var body = new StackPanel { Children = { circle } };
        if (TimedOut)
            body.Children.Add(new TextBlock { Text = L.T("انتهى الوقت"), FontSize = F(32), FontWeight = FontWeights.Bold, Foreground = ClockLow, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) });
        body.Children.Add(new TextBlock { Text = _preview ? L.T("انتهت المعاينة (لم يُرسل شيء)") : L.T("تم إرسال إجاباتك إلى الأستاذ"), FontSize = F(28), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        if (StudentName is not null)
            body.Children.Add(new TextBlock { Text = StudentName, FontSize = F(18), Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
        body.Children.Add(new TextBlock
        {
            Text = _score ?? "", FontSize = F(42), FontWeight = FontWeights.Bold, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 18, 0, 18), Visibility = _score is null ? Visibility.Collapsed : Visibility.Visible,
        });
        body.Children.Add(close);
        _page.Content = Card(body, 640);
    }

    // ---------------------------------------------------------------- helpers

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static UIElement Docked(UIElement e, Dock dock)
    {
        DockPanel.SetDock(e, dock);
        return e;
    }

    /// <summary>White rounded card on a soft shadow, stretched up to <paramref name="maxWidth"/> and centred beyond it.</summary>
    static UIElement Card(UIElement content, double maxWidth) => new Grid
    {
        MaxWidth = maxWidth,
        VerticalAlignment = VerticalAlignment.Top,
        Children =
        {
            new Border { Background = Frozen(Color.FromArgb(0x14, 0x10, 0x2A, 0x50)), CornerRadius = new CornerRadius(20), Margin = new Thickness(-1, 2, -1, -6) },
            new Border
            {
                Background = Brushes.White, CornerRadius = new CornerRadius(18), BorderBrush = Frozen(Color.FromRgb(0xE3, 0xE8, 0xF0)),
                BorderThickness = new Thickness(1), Padding = new Thickness(40, 32, 40, 32), Child = content,
            },
        },
    };

    Border Chip(string text, Brush back, Brush ink, double size, bool center = false) => new()
    {
        Background = back, CornerRadius = new CornerRadius(30), Padding = new Thickness(14, 4, 14, 5), Margin = new Thickness(0, 0, 8, 4),
        HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left,
        Child = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = ink },
    };

    Border Stat(string value, string label) => new()
    {
        Background = Tile, CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 10, 10, 12), Margin = new Thickness(6, 0, 6, 0),
        Child = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = value, FontSize = F(26), FontWeight = FontWeights.Bold, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = label, FontSize = F(14), Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center },
            },
        },
    };

    Button Primary(string text) => Big(text, Accent, Accent, Brushes.White);

    Button Secondary(string text) => Big(text, Brushes.White, Line, Ink);

    Button Big(string text, Brush back, Brush border, Brush ink)
    {
        var b = Flat(new TextBlock { Text = text, FontSize = F(19), FontWeight = FontWeights.SemiBold, Foreground = ink }, back, border, 1.5, 12, new Thickness(30, 11, 30, 12));
        b.MinWidth = 170;
        b.HorizontalAlignment = HorizontalAlignment.Center;
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        return b;
    }

    static Button Flat(object content, Brush back, Brush border, double thickness, double radius, Thickness padding) => new()
    {
        Content = content,
        Background = back,
        BorderBrush = border,
        BorderThickness = new Thickness(thickness),
        Padding = padding,
        Template = Rounded(radius),
        FocusVisualStyle = FocusRing(radius),
        Cursor = Cursors.Hand,
    };

    static readonly Dictionary<double, ControlTemplate> Templates = new();
    static readonly Dictionary<double, Style> Rings = new();
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    /// <summary>A flat rounded button: darker while hovered / pressed, faded when disabled.</summary>
    static ControlTemplate Rounded(double radius)
    {
        if (Templates.TryGetValue(radius, out var t)) return t;
        var r = radius.ToString(CultureInfo.InvariantCulture);
        t = (ControlTemplate)XamlReader.Parse($@"
<ControlTemplate {Ns} TargetType='Button'>
  <Border CornerRadius='{r}' Background='{{TemplateBinding Background}}' BorderBrush='{{TemplateBinding BorderBrush}}'
          BorderThickness='{{TemplateBinding BorderThickness}}' SnapsToDevicePixels='True'>
    <Grid>
      <Border x:Name='Shade' CornerRadius='{r}' Background='#0B2545' Opacity='0' Margin='-1' />
      <ContentPresenter Margin='{{TemplateBinding Padding}}' RecognizesAccessKey='False'
                        HorizontalAlignment='{{TemplateBinding HorizontalContentAlignment}}' VerticalAlignment='{{TemplateBinding VerticalContentAlignment}}' />
    </Grid>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Shade' Property='Opacity' Value='0.06' /></Trigger>
    <Trigger Property='IsPressed' Value='True'><Setter TargetName='Shade' Property='Opacity' Value='0.14' /></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4' /></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");
        Templates[radius] = t;
        return t;
    }

    /// <summary>Amber ring around the button reached with Tab (not after a click).</summary>
    static Style FocusRing(double radius)
    {
        if (Rings.TryGetValue(radius, out var s)) return s;
        var r = (radius + 4).ToString(CultureInfo.InvariantCulture);
        s = (Style)XamlReader.Parse($@"
<Style {Ns} TargetType='Control'>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate><Border CornerRadius='{r}' BorderBrush='#F59E0B' BorderThickness='3' Margin='-4' /></ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>");
        Rings[radius] = s;
        return s;
    }

    static Image? Picture(string? base64, double maxHeight) =>
        Decode(base64) is { } img
            ? new Image { Source = img, MaxHeight = maxHeight, Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 8), FlowDirection = FlowDirection.LeftToRight }
            : null;

    /// <summary>Decoded once: drag questions draw their page again after every move.</summary>
    static readonly Dictionary<string, BitmapImage?> Decoded = new();

    static BitmapImage? Decode(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return null;
        if (Decoded.TryGetValue(base64!, out var known)) return known;
        BitmapImage? img = null;
        try
        {
            img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
            img.EndInit();
            img.Freeze();
        }
        catch (Exception ex)
        {
            Log.Error("Quiz picture could not be shown", ex);
            img = null;
        }
        if (Decoded.Count > 200) Decoded.Clear();
        Decoded[base64!] = img;
        return img;
    }

    // ---------------------------------------------------------------- stays on top until submitted

    IntPtr Handle => new WindowInteropHelper(this).Handle;

    void Reassert()
    {
        if (_preview) return;
        var h = Handle;
        if (h == IntPtr.Zero) return;
        Native.SetWindowPos(h, Native.HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
            Native.SWP_SHOWWINDOW | Native.SWP_NOACTIVATE);
    }

    void KeepInFront()
    {
        if (_submitted || _asking || _dragging || !IsVisible) return; // the "finish?" message box must stay usable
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
