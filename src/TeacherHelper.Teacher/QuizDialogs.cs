using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TeacherHelper.Teacher;

/// <summary>Asked each time a quiz is sent: kind (فرض / امتحان / نشاط), class, group, text size on the student PCs.</summary>
sealed class QuizStartDialog : Window
{
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8));

    readonly TeacherSettings _settings;
    readonly List<RadioButton> _kinds = new();
    readonly ComboBox _class = new() { IsEditable = true, FontSize = 15, Padding = new Thickness(4, 3, 4, 3) };
    readonly ComboBox _group = new() { IsEditable = true, FontSize = 15, Padding = new Thickness(4, 3, 4, 3) };
    readonly ComboBox _font = new() { FontSize = 14 };
    readonly CheckBox _wait = new() { Margin = new Thickness(0, 14, 0, 0), FontSize = 14 };

    QuizStartDialog(Window owner, Quiz quiz, string targets, TeacherSettings settings)
    {
        _settings = settings;
        Title = "بدء الاختبار";
        Owner = owner;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        ShowInTaskbar = false;

        var last = settings.LastQuizSetup ?? new QuizSetup();
        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        panel.Children.Add(new TextBlock { Text = quiz.Title, FontSize = 19, FontWeight = FontWeights.Bold, Foreground = Accent, TextWrapping = TextWrapping.Wrap });
        var time = quiz.DurationMinutes > 0 ? $"{quiz.DurationMinutes} دقيقة" : "بدون وقت محدد";
        panel.Children.Add(new TextBlock
        {
            Text = $"{quiz.Questions.Count} سؤال — {QuizText.Number(quiz.MaxPoints)} نقطة — {time}",
            Foreground = Brushes.Gray, Margin = new Thickness(0, 2, 0, 14),
        });

        panel.Children.Add(Label("نوع الاختبار:"));
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 12) };
        foreach (var kind in QuizSetup.Kinds)
        {
            var radio = new RadioButton
            {
                Content = kind, GroupName = "kind", FontSize = 15, Margin = new Thickness(0, 0, 24, 0),
                IsChecked = kind == last.Kind, VerticalContentAlignment = VerticalAlignment.Center,
            };
            _kinds.Add(radio);
            kinds.Children.Add(radio);
        }
        if (!_kinds.Any(k => k.IsChecked == true)) _kinds[0].IsChecked = true;
        panel.Children.Add(kinds);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var classPanel = new StackPanel { Children = { Label("القسم: (مثال: 1 م 3)"), _class } };
        var groupPanel = new StackPanel { Children = { Label("الفوج:"), _group } };
        Grid.SetColumn(groupPanel, 2);
        grid.Children.Add(classPanel);
        grid.Children.Add(groupPanel);
        panel.Children.Add(grid);
        foreach (var c in settings.RecentQuizClasses) _class.Items.Add(c);
        _class.Text = last.ClassName;
        foreach (var g in new[] { "1", "2", "3" }) _group.Items.Add(g);
        _group.Text = last.Group.Length > 0 ? last.Group : "1";

        panel.Children.Add(Label("حجم الخط عند التلاميذ:", top: 14));
        foreach (var p in QuizSetup.FontChoices) _font.Items.Add(new ComboBoxItem { Content = FontText(p), Tag = p });
        int font = Array.IndexOf(QuizSetup.FontChoices, last.FontPercent);
        _font.SelectedIndex = font >= 0 ? font : Array.IndexOf(QuizSetup.FontChoices, 100);
        panel.Children.Add(_font);
        panel.Children.Add(new TextBlock
        {
            Text = "خط أصغر يصعّب قراءة شاشة الزميل. يمكنك تغييره أثناء الاختبار من نافذة النتائج.",
            Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        });

        _wait.IsChecked = last.WaitForStart;
        _wait.Content = new TextBlock
        {
            Text = "انتظار التلاميذ حتى يكتبوا أسماءهم، ثم أبدأ الاختبار بنفسي (يبدأ الوقت عند الضغط على «ابدأ» في نافذة النتائج)",
            TextWrapping = TextWrapping.Wrap,
        };
        panel.Children.Add(_wait);

        panel.Children.Add(new TextBlock { Text = "سيُرسل إلى: " + targets, Margin = new Thickness(0, 14, 0, 0), TextWrapping = TextWrapping.Wrap });

        var ok = new Button
        {
            Content = "ابدأ الاختبار", IsDefault = true, Padding = new Thickness(18, 6, 18, 6),
            Background = Accent, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
        };
        var cancel = new Button { Content = "إلغاء", IsCancel = true, Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(8, 0, 0, 0) };
        ok.Click += (_, _) => Accept();
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0),
            Children = { ok, cancel },
        });
        Content = panel;
        Loaded += (_, _) => _class.Focus();
    }

    public static string FontText(int percent) => percent == 100 ? "100% (عادي)" : percent + "%";

    static TextBlock Label(string text, double top = 0) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };

    QuizSetup? Result { get; set; }

    void Accept()
    {
        var className = _class.Text.Trim();
        if (className.Length == 0)
        {
            Dialogs.Warn("اكتب اسم القسم (مثلاً: 1 م 3).");
            _class.Focus();
            return;
        }
        Result = new QuizSetup
        {
            Kind = _kinds.First(k => k.IsChecked == true).Content.ToString(),
            ClassName = className,
            Group = _group.Text.Trim(),
            FontPercent = (_font.SelectedItem as ComboBoxItem)?.Tag is int p ? p : 100,
            WaitForStart = _wait.IsChecked == true,
        };
        _settings.LastQuizSetup = Result;
        _settings.RecentQuizClasses.RemoveAll(c => c == className);
        _settings.RecentQuizClasses.Insert(0, className);
        if (_settings.RecentQuizClasses.Count > 12) _settings.RecentQuizClasses.RemoveRange(12, _settings.RecentQuizClasses.Count - 12);
        _settings.Save();
        DialogResult = true;
    }

    public static QuizSetup? Ask(Window owner, Quiz quiz, string targets, TeacherSettings settings)
    {
        var dlg = new QuizStartDialog(owner, quiz, targets, settings);
        return dlg.ShowDialog() == true ? dlg.Result : null;
    }
}

/// <summary>Ticks some questions of a quiz (to import them into the open quiz, or to export them to a new file).</summary>
sealed class QuestionPicker : Window
{
    readonly List<CheckBox> _boxes = new();
    readonly Button _ok;
    readonly string _action;

    QuestionPicker(Window owner, string title, IReadOnlyList<QuizQuestion> questions, string action)
    {
        _action = action;
        Title = title;
        Owner = owner;
        Width = Math.Min(680, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(620, SystemParameters.WorkArea.Height - 20);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        ShowInTaskbar = false;

        var all = new CheckBox { Content = "تحديد الكل", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        var list = new StackPanel();
        for (int i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            var text = q.Text.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (text.Length == 0) text = q.Image is not null ? "(صورة)" : "(فارغ)";
            if (text.Length > 90) text = text.Substring(0, 90) + "…";
            var details = QuizText.Number(q.Points) + " ن" + QuizText.KindNote(q) + (q.Image is not null && q.Text.Trim().Length > 0 ? " — صورة" : "");
            var box = new CheckBox
            {
                Margin = new Thickness(0, 3, 0, 3), Tag = q, VerticalContentAlignment = VerticalAlignment.Top,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = $"{i + 1}. {text}", TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = details, Foreground = Brushes.Gray, FontSize = 12 },
                    },
                },
            };
            box.Checked += (_, _) => Update();
            box.Unchecked += (_, _) => Update();
            _boxes.Add(box);
            list.Children.Add(box);
        }
        all.Checked += (_, _) => { foreach (var b in _boxes) b.IsChecked = true; };
        all.Unchecked += (_, _) => { foreach (var b in _boxes) b.IsChecked = false; };

        _ok = new Button { Content = action, IsDefault = true, Padding = new Thickness(18, 5, 18, 5), IsEnabled = false };
        _ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "إلغاء", IsCancel = true, Padding = new Thickness(18, 5, 18, 5), Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Children = { _ok, cancel } };

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(all, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(all);
        root.Children.Add(buttons);
        root.Children.Add(new Border
        {
            BorderBrush = Brushes.Gainsboro, BorderThickness = new Thickness(1), Background = Brushes.White, Padding = new Thickness(8),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list },
        });
        Content = root;
    }

    void Update()
    {
        int n = _boxes.Count(b => b.IsChecked == true);
        _ok.IsEnabled = n > 0;
        _ok.Content = n > 0 ? $"{_action} ({n})" : _action;
    }

    /// <summary>The ticked questions in their order, or null when cancelled.</summary>
    public static List<QuizQuestion>? Pick(Window owner, string title, IReadOnlyList<QuizQuestion> questions, string action)
    {
        var dlg = new QuestionPicker(owner, title, questions, action);
        return dlg.ShowDialog() == true ? dlg._boxes.Where(b => b.IsChecked == true).Select(b => (QuizQuestion)b.Tag).ToList() : null;
    }
}
