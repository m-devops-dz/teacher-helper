using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TeacherHelper.Shared;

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

    // Class list from the school's marks file
    readonly CheckBox _useRoster = new() { Margin = new Thickness(0, 14, 0, 0), FontSize = 14, Content = L.T("أسماء التلاميذ من ملف النقاط (Excel) — يختار التلميذ اسمه") };
    readonly StackPanel _rosterPanel = new() { Margin = new Thickness(22, 6, 0, 0) };
    readonly TextBlock _rosterFile = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FlowDirection = L.Flow };
    readonly ComboBox _rosterSheet = new() { FontSize = 14, Margin = new Thickness(0, 6, 0, 0) };
    readonly RadioButton _rosterSuggest = new() { GroupName = "roster", Content = L.T("يكتب أول الحروف ثم يختار من الاقتراحات"), Margin = new Thickness(0, 8, 0, 0) };
    readonly RadioButton _rosterPick = new() { GroupName = "roster", Content = L.T("يختار اسمه من القائمة فقط (بدون كتابة)"), Margin = new Thickness(0, 4, 0, 0) };
    readonly CheckBox _rosterOthers = new() { Content = L.T("السماح بأسماء غير موجودة في القائمة"), Margin = new Thickness(0, 6, 0, 0) };
    GradeBook? _book;

    /// <summary>The teacher typed or chose a class in this dialog: choosing a sheet no longer replaces it.</summary>
    bool _classTyped;
    bool _settingClass;

    QuizStartDialog(Window owner, Quiz quiz, string targets, TeacherSettings settings)
    {
        _settings = settings;
        Title = L.T("بدء الاختبار");
        Owner = owner;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        ShowInTaskbar = false;

        var last = settings.LastQuizSetup ?? new QuizSetup();
        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        panel.Children.Add(new TextBlock { Text = quiz.Title, FontSize = 19, FontWeight = FontWeights.Bold, Foreground = Accent, TextWrapping = TextWrapping.Wrap });
        var time = quiz.DurationMinutes > 0 ? L.T("{0} دقيقة", quiz.DurationMinutes) : L.T("بدون وقت محدد");
        panel.Children.Add(new TextBlock
        {
            Text = L.T("{0} سؤال — {1} نقطة — {2}", quiz.Questions.Count, QuizText.Number(quiz.MaxPoints), time),
            Foreground = Brushes.Gray, Margin = new Thickness(0, 2, 0, 14),
        });

        panel.Children.Add(Label(L.T("نوع الاختبار:")));
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 12) };
        foreach (var kind in QuizSetup.Kinds)
        {
            var radio = new RadioButton
            {
                Content = QuizSetup.KindLabel(kind), Tag = kind, GroupName = "kind", FontSize = 15, Margin = new Thickness(0, 0, 24, 0),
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
        var classPanel = new StackPanel { Children = { Label(L.T("القسم: (مثال: 1 م 3)")), _class } };
        var groupPanel = new StackPanel { Children = { Label(L.T("الفوج:")), _group } };
        Grid.SetColumn(groupPanel, 2);
        grid.Children.Add(classPanel);
        grid.Children.Add(groupPanel);
        panel.Children.Add(grid);
        foreach (var c in settings.RecentQuizClasses) _class.Items.Add(c);
        SetClass(last.ClassName);
        foreach (var g in new[] { "1", "2", "3" }) _group.Items.Add(g);
        _group.Text = last.Group.Length > 0 ? last.Group : "1";

        panel.Children.Add(Label(L.T("حجم الخط عند التلاميذ:"), top: 14));
        foreach (var p in QuizSetup.FontChoices) _font.Items.Add(new ComboBoxItem { Content = FontText(p), Tag = p });
        int font = Array.IndexOf(QuizSetup.FontChoices, last.FontPercent);
        _font.SelectedIndex = font >= 0 ? font : Array.IndexOf(QuizSetup.FontChoices, 100);
        panel.Children.Add(_font);
        panel.Children.Add(new TextBlock
        {
            Text = L.T("خط أصغر يصعّب قراءة شاشة الزميل. يمكنك تغييره أثناء الاختبار من نافذة النتائج."),
            Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        });

        _wait.IsChecked = last.WaitForStart;
        _wait.Content = new TextBlock
        {
            Text = L.T("انتظار التلاميذ حتى يكتبوا أسماءهم، ثم أبدأ الاختبار بنفسي (يبدأ الوقت عند الضغط على «ابدأ» في نافذة النتائج)"),
            TextWrapping = TextWrapping.Wrap,
        };
        panel.Children.Add(_wait);

        // --- names from the marks file
        _useRoster.IsChecked = last.UseRoster && File.Exists(last.RosterFile);
        panel.Children.Add(_useRoster);
        var browse = new Button { Content = L.T("اختيار الملف..."), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
        var fileLine = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        fileLine.Children.Add(browse);
        fileLine.Children.Add(_rosterFile);
        _rosterPanel.Children.Add(fileLine);
        _rosterPanel.Children.Add(_rosterSheet);
        _rosterPanel.Children.Add(_rosterSuggest);
        _rosterPanel.Children.Add(_rosterPick);
        _rosterPanel.Children.Add(_rosterOthers);
        _rosterPanel.Children.Add(new TextBlock
        {
            Text = L.T("بعد الاختبار: «النقاط في ملف المدرسة» في نافذة النتائج يكتب النقاط في نفس الملف."),
            Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        });
        panel.Children.Add(_rosterPanel);
        _rosterPick.IsChecked = last.RosterPickOnly;
        _rosterSuggest.IsChecked = !last.RosterPickOnly;
        _rosterOthers.IsChecked = last.RosterOthers;
        browse.Click += (_, _) => BrowseRoster();
        _useRoster.Click += (_, _) =>
        {
            if (_useRoster.IsChecked == true && _book is null
                && !(File.Exists(last.RosterFile) && LoadRoster(last.RosterFile, last.RosterSheet)) && !BrowseRoster())
                _useRoster.IsChecked = false;
            UpdateRoster();
        };
        _rosterSheet.SelectionChanged += (_, _) =>
        {
            // The class from the sheet's name, unless the teacher wrote another one here (or the box is empty).
            if (_rosterSheet.SelectedItem is GradeSheet sh && (!_classTyped || _class.Text.Trim().Length == 0)) SetClass(sh.Title);
        };
        _class.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler((_, _) => { if (!_settingClass && _class.IsKeyboardFocusWithin) _classTyped = true; }));
        _class.SelectionChanged += (_, _) => { if (!_settingClass && _class.IsDropDownOpen) _classTyped = true; };
        if (_useRoster.IsChecked == true)
        {
            LoadRoster(last.RosterFile, last.RosterSheet);
            // The same sheet as last time: the class written then is kept (it may have been changed by hand).
            if ((_rosterSheet.SelectedItem as GradeSheet)?.Name == last.RosterSheet && last.ClassName.Length > 0) SetClass(last.ClassName);
        }
        UpdateRoster();

        panel.Children.Add(new TextBlock { Text = L.T("سيُرسل إلى: ") + targets, Margin = new Thickness(0, 14, 0, 0), TextWrapping = TextWrapping.Wrap });

        var ok = new Button
        {
            Content = L.T("ابدأ الاختبار"), IsDefault = true, Padding = new Thickness(18, 6, 18, 6),
            Background = Accent, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
        };
        var cancel = new Button { Content = L.T("إلغاء"), IsCancel = true, Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(8, 0, 0, 0) };
        ok.Click += (_, _) => Accept();
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0),
            Children = { ok, cancel },
        });
        Content = panel;
        Loaded += (_, _) => _class.Focus();
    }

    public static string FontText(int percent) => percent == 100 ? L.T("100% (عادي)") : percent + "%";

    static TextBlock Label(string text, double top = 0) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };

    QuizSetup? Result { get; set; }

    void SetClass(string text)
    {
        _settingClass = true;
        _class.Text = text;
        _settingClass = false;
    }

    void UpdateRoster()
    {
        _rosterPanel.Visibility = _useRoster.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _rosterFile.Text = _book is null ? L.T("لم يُختر ملف") : Path.GetFileName(_book.Path);
        _rosterFile.ToolTip = _book?.Path;
    }

    bool BrowseRoster()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("ملف النقاط من موقع المدرسة"),
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = _book?.Path ?? "",
        };
        if (_book is not null) dlg.InitialDirectory = Path.GetDirectoryName(_book.Path);
        if (dlg.ShowDialog(this) != true) return false;
        bool ok = LoadRoster(dlg.FileName, (_rosterSheet.SelectedItem as GradeSheet)?.Name);
        UpdateRoster();
        return ok;
    }

    bool LoadRoster(string path, string? sheet)
    {
        try
        {
            var book = GradeBook.Load(path);
            if (book.Sheets.Count == 0)
            {
                Dialogs.Warn(L.T("لم أجد في هذا الملف قائمة تلاميذ (سطر «اللقب» و«الاسم»)."));
                return false;
            }
            _book = book;
            _rosterSheet.Items.Clear();
            foreach (var s in book.Sheets) _rosterSheet.Items.Add(s);
            _rosterSheet.SelectedItem = book.Sheets.FirstOrDefault(s => s.Name == sheet) ?? book.Sheets[0];
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Reading the marks file {path} failed", ex);
            Dialogs.Warn(L.T("تعذرت قراءة الملف: ") + ex.Message);
            return false;
        }
    }

    void Accept()
    {
        var className = _class.Text.Trim();
        if (className.Length == 0)
        {
            Dialogs.Warn(L.T("اكتب اسم القسم (مثلاً: 1 م 3)."));
            _class.Focus();
            return;
        }
        var sheet = _useRoster.IsChecked == true ? _rosterSheet.SelectedItem as GradeSheet : null;
        if (_useRoster.IsChecked == true && (_book is null || sheet is null))
        {
            Dialogs.Warn(L.T("اختر ملف النقاط والفوج، أو ألغِ «أسماء التلاميذ من ملف النقاط»."));
            return;
        }
        var previous = _settings.LastQuizSetup ?? new QuizSetup();
        Result = new QuizSetup
        {
            Kind = (string)_kinds.First(k => k.IsChecked == true).Tag,
            ClassName = className,
            Group = _group.Text.Trim(),
            FontPercent = (_font.SelectedItem as ComboBoxItem)?.Tag is int p ? p : 100,
            WaitForStart = _wait.IsChecked == true,
            UseRoster = sheet is not null,
            // Kept when unticked, to offer the same file next time.
            RosterFile = _book?.Path ?? previous.RosterFile,
            RosterSheet = sheet?.Name ?? previous.RosterSheet,
            RosterPickOnly = _rosterPick.IsChecked == true,
            RosterOthers = _rosterOthers.IsChecked == true,
            Roster = sheet?.RosterNames() ?? new List<string>(),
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
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        ShowInTaskbar = false;

        var all = new CheckBox { Content = L.T("تحديد الكل"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        var list = new StackPanel();
        for (int i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            var text = q.Text.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (text.Length == 0) text = q.Image is not null ? L.T("(صورة)") : L.T("(فارغ)");
            if (text.Length > 90) text = text.Substring(0, 90) + "…";
            var details = QuizText.Number(q.Points) + L.T(" ن") + QuizText.KindNote(q) + (q.Image is not null && q.Text.Trim().Length > 0 ? L.T(" — صورة") : "");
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
        var cancel = new Button { Content = L.T("إلغاء"), IsCancel = true, Padding = new Thickness(18, 5, 18, 5), Margin = new Thickness(8, 0, 0, 0) };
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
