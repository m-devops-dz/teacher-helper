using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Writes / opens / saves a multiple-choice quiz (pictures allowed; one or several correct answers; 0.5 to 2 points
/// per question), imports / exports some of its questions, and sends it to the class.
/// </summary>
sealed class QuizEditorWindow : Window
{
    const int MaxAnswers = 6;
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8));
    static readonly Brush Orange = new SolidColorBrush(Color.FromRgb(0xC7, 0x7C, 0x0E));

    readonly TeacherSettings _settings;
    readonly string _targets;
    Quiz _quiz = NewQuiz();
    string? _path;
    QuizQuestion? _current;
    bool _renaming, _loading;

    readonly TextBox _title = new() { FontSize = 16, Width = 300, Padding = new Thickness(4, 2, 4, 2), VerticalAlignment = VerticalAlignment.Center };
    readonly ListBox _list = new() { FontSize = 13 };
    readonly StackPanel _editor = new() { Margin = new Thickness(16) };
    readonly TextBlock _info = new() { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };

    // Settings tab
    readonly CheckBox _shuffle = new() { Content = "ترتيب الأجوبة عشوائي (يختلف من حاسوب لآخر)", Margin = new Thickness(0, 4, 0, 4) };
    readonly CheckBox _showScore = new() { Content = "إظهار النتيجة للتلميذ في النهاية", Margin = new Thickness(0, 4, 0, 4) };
    readonly TextBox _duration = new() { Width = 54, Padding = new Thickness(4, 2, 4, 2), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly RadioButton _missingZero = Choice("missing", "لا تُحتسب النقطة (0)");
    readonly RadioButton _missingHalf = Choice("missing", "تُحتسب نصف العلامة");
    readonly RadioButton _wrongHalf = Choice("wrong", "تُحتسب نصف العلامة");
    readonly RadioButton _wrongZero = Choice("wrong", "لا تُحتسب العلامة (0)");
    readonly TextBlock _totals = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Accent, Margin = new Thickness(0, 4, 0, 0) };

    public QuizEditorWindow(Window owner, string targets, TeacherSettings settings)
    {
        Title = "منشئ الاختبارات";
        Owner = owner;
        _settings = settings;
        _targets = targets;
        // Never larger than the screen (1024×768 projectors, small VMs): in RTL the cut-off side would be the start.
        Width = Math.Min(1100, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(760, SystemParameters.WorkArea.Height - 20);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF4));

        // --- top bar
        var sendBtn = new Button
        {
            Content = "إرسال إلى: " + targets,
            Padding = new Thickness(16, 6, 16, 6),
            Background = Accent,
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        sendBtn.Click += (_, _) => Send();
        var top = new DockPanel { Margin = new Thickness(12, 10, 12, 10) };
        top.Children.Add(Docked(sendBtn, Dock.Left));
        top.Children.Add(new WrapPanel // wraps on small screens instead of hiding the buttons
        {
            Children =
            {
                new TextBlock { Text = "العنوان:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) },
                _title,
                new Border { Width = 16 },
                Small("جديد", (_, _) => { if (ConfirmDiscard()) Load(NewQuiz(), null); }),
                Small("فتح...", (_, _) => Open()),
                Small("حفظ", (_, _) => Save()),
                new Border { Width = 12 },
                Small("استيراد أسئلة...", (_, _) => Import(), "إضافة أسئلة من اختبار آخر إلى هذا الاختبار"),
                Small("تصدير أسئلة...", (_, _) => Export(), "حفظ بعض أسئلة هذا الاختبار في ملف جديد"),
                Small("التقارير السابقة", (_, _) => OpenReports(), "التقارير المحفوظة تلقائياً: صورة لكل تلميذ، صورة القسم، ملف Excel"),
            },
        });
        _title.TextChanged += (_, _) => _quiz.Title = _title.Text;

        // --- questions tab: list on the side, the question being edited beside it
        _list.SelectionChanged += (_, _) =>
        {
            if (_renaming) return;
            if (_list.SelectedIndex >= 0 && _list.SelectedIndex < _quiz.Questions.Count) Edit(_quiz.Questions[_list.SelectedIndex]);
        };
        var listButtons = new UniformGrid
        {
            Columns = 2,
            Margin = new Thickness(0, 6, 0, 0),
            Children =
            {
                Small("+ سؤال", (_, _) => AddQuestion()),
                Small("حذف السؤال", (_, _) => DeleteQuestion()),
                Small("▲ للأعلى", (_, _) => MoveQuestion(-1)),
                Small("▼ للأسفل", (_, _) => MoveQuestion(1)),
            },
        };
        var side = new DockPanel { Width = 280, Margin = new Thickness(0, 8, 0, 8) };
        side.Children.Add(Docked(listButtons, Dock.Bottom));
        side.Children.Add(Docked(_info, Dock.Bottom));
        side.Children.Add(_list);
        var questions = new DockPanel();
        questions.Children.Add(Docked(side, Dock.Left));
        questions.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border { Background = Brushes.White, Margin = new Thickness(12, 8, 0, 8), Child = _editor },
        });

        var tabs = new TabControl { Margin = new Thickness(12, 10, 12, 12), Padding = new Thickness(8, 0, 8, 0) };
        tabs.Items.Add(new TabItem { Header = Header("الأسئلة"), Content = questions });
        tabs.Items.Add(new TabItem { Header = Header("إعدادات الاختبار"), Content = SettingsPage() });

        var root = new DockPanel();
        root.Children.Add(Docked(new Border { Background = Brushes.White, BorderBrush = Brushes.Gainsboro, BorderThickness = new Thickness(0, 0, 0, 1), Child = top }, Dock.Top));
        root.Children.Add(tabs);
        Content = root;

        // The quiz opened or saved last time (it may be in the teacher's own folder), else the newest saved one.
        QuizStore.Prepare();
        var last = File.Exists(_settings.LastQuizFile) ? _settings.LastQuizFile : QuizStore.List().FirstOrDefault();
        if (last is not null) TryLoad(last);
        else Load(_quiz, null);
    }

    /// <summary>Set when the teacher pressed "send" (the quiz to start), with what they entered before starting.</summary>
    public Quiz? Result { get; private set; }
    public QuizSetup? Setup { get; private set; }

    static Quiz NewQuiz()
    {
        var quiz = new Quiz();
        quiz.Questions.Add(NewQuestion());
        return quiz;
    }

    static QuizQuestion NewQuestion()
    {
        var q = new QuizQuestion();
        for (int i = 0; i < 4; i++) q.Answers.Add(new QuizChoice { Correct = i == 0 });
        return q;
    }

    static bool IsBlank(QuizQuestion q) => string.IsNullOrWhiteSpace(q.Text) && q.Image is null && q.Filled().Count == 0;

    void Load(Quiz quiz, string? path)
    {
        _loading = true;
        _quiz = quiz;
        _path = path;
        _title.Text = quiz.Title;
        _shuffle.IsChecked = quiz.ShuffleAnswers;
        _showScore.IsChecked = quiz.ShowScore;
        _duration.Text = quiz.DurationMinutes.ToString();
        (quiz.HalfIfMissing ? _missingHalf : _missingZero).IsChecked = true;
        (quiz.HalfIfWrong ? _wrongHalf : _wrongZero).IsChecked = true;
        _loading = false;
        if (_quiz.Questions.Count == 0) _quiz.Questions.Add(NewQuestion());
        RefreshList(0);
    }

    void RefreshList(int select)
    {
        _list.Items.Clear();
        for (int i = 0; i < _quiz.Questions.Count; i++) _list.Items.Add(ListText(i));
        _list.SelectedIndex = Math.Max(0, Math.Min(select, _quiz.Questions.Count - 1));
        UpdateInfo(_path is null ? " — غير محفوظ" : "");
    }

    void UpdateInfo(string suffix)
    {
        var totals = $"{_quiz.Questions.Count} سؤال — {QuizText.Number(_quiz.MaxPoints)} نقطة";
        _info.Text = totals + suffix;
        int multiple = _quiz.Questions.Count(q => q.Multiple);
        _totals.Text = "المجموع: " + totals + (multiple > 0 ? $" — {multiple} منها بعدة إجابات صحيحة" : "");
    }

    string ListText(int i)
    {
        var q = _quiz.Questions[i];
        var text = q.Text.Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (text.Length == 0) text = q.Image is not null ? "(صورة)" : "(فارغ)";
        if (text.Length > 34) text = text.Substring(0, 34) + "…";
        var tags = q.Points != 1 ? $"  [{QuizText.Number(q.Points)} ن]" : "";
        if (q.Multiple) tags += "  ☑";
        return $"{i + 1}. {text}\u200F{tags}"; // right-to-left mark: "LAN." at the end of the text garbled the tags
    }

    /// <summary>Rewrites one list entry without rebuilding the editor (focus would be lost).</summary>
    void RenameEntry(int index)
    {
        _renaming = true;
        _list.Items[index] = ListText(index);
        _list.SelectedIndex = index;
        _renaming = false;
    }

    // ---------------------------------------------------------------- settings tab

    UIElement SettingsPage()
    {
        _shuffle.Checked += (_, _) => _quiz.ShuffleAnswers = true;
        _shuffle.Unchecked += (_, _) => _quiz.ShuffleAnswers = false;
        _showScore.Checked += (_, _) => _quiz.ShowScore = true;
        _showScore.Unchecked += (_, _) => _quiz.ShowScore = false;
        _duration.TextChanged += (_, _) =>
        {
            var text = _duration.Text.Trim();
            // Not a number: -1, which Quiz.Problem() reports when sending.
            _quiz.DurationMinutes = text.Length == 0 ? 0 : int.TryParse(text, out int minutes) ? minutes : -1;
        };
        _duration.ToolTip = "يظهر الوقت المتبقي عند التلميذ؛ عند انتهائه تُرسل إجاباته تلقائياً. يمكنك إضافة وقت أثناء الاختبار.";
        _missingHalf.Checked += (_, _) => { if (!_loading) _quiz.HalfIfMissing = true; };
        _missingZero.Checked += (_, _) => { if (!_loading) _quiz.HalfIfMissing = false; };
        _wrongHalf.Checked += (_, _) => { if (!_loading) _quiz.HalfIfWrong = true; };
        _wrongZero.Checked += (_, _) => { if (!_loading) _quiz.HalfIfWrong = false; };

        var page = new StackPanel { Margin = new Thickness(20, 16, 20, 16), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(Section("عام"));
        page.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4),
            Children =
            {
                new TextBlock { Text = "مدة الاختبار:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) },
                _duration,
                new TextBlock { Text = "دقيقة (0 = بدون وقت محدد)", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) },
            },
        });
        page.Children.Add(_shuffle);
        page.Children.Add(_showScore);
        page.Children.Add(Note("ترتيب الأسئلة عشوائي دائماً. يُطلب نوع الاختبار (فرض، امتحان، نشاط) والقسم والفوج وحجم الخط عند الإرسال."));

        page.Children.Add(Section("الأسئلة ذات عدة إجابات صحيحة"));
        page.Children.Add(Question("إذا اختار التلميذ بعض الإجابات الصحيحة فقط (نسي إجابة صحيحة) دون أي إجابة خاطئة:"));
        page.Children.Add(Row(_missingZero, _missingHalf));
        page.Children.Add(Question("إذا اختار كل الإجابات الصحيحة وأضاف معها إجابة خاطئة:"));
        page.Children.Add(Row(_wrongHalf, _wrongZero));
        page.Children.Add(Note("كل الإجابات الصحيحة ولا شيء غيرها: العلامة كاملة. نسيان إجابة صحيحة وإضافة خاطئة معاً، أو اختيار كل الأجوبة: صفر. " +
                               "الأسئلة ذات الإجابة الواحدة: العلامة كاملة أو صفر."));

        page.Children.Add(Section("النقاط"));
        page.Children.Add(Note("نقاط كل سؤال (0.5 أو 1 أو 1.5 أو 2) تُختار في صفحة السؤال. التقرير يعطي النتيجة على المجموع وعلى 20."));
        page.Children.Add(_totals);

        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Background = Brushes.White, Margin = new Thickness(0, 8, 0, 8), Child = page } };

        static TextBlock Section(string text) => new()
        {
            Text = text, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Accent, Margin = new Thickness(0, 14, 0, 6),
        };
        static TextBlock Question(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 2) };
        static TextBlock Note(string text) => new() { Text = text, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        static StackPanel Row(params UIElement[] items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 2, 0, 2) };
            foreach (var i in items) row.Children.Add(i);
            return row;
        }
    }

    static RadioButton Choice(string group, string text) =>
        new() { GroupName = group, Content = text, Margin = new Thickness(0, 2, 28, 2), VerticalContentAlignment = VerticalAlignment.Center };

    // ---------------------------------------------------------------- question editor

    void Edit(QuizQuestion q)
    {
        _current = q;
        _editor.Children.Clear();
        int index = _quiz.Questions.IndexOf(q);

        _editor.Children.Add(new TextBlock { Text = $"السؤال {index + 1}", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Accent });
        var text = new TextBox { Text = q.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, FontSize = 16, Margin = new Thickness(0, 6, 0, 6) };
        text.TextChanged += (_, _) =>
        {
            q.Text = text.Text;
            RenameEntry(index);
        };
        _editor.Children.Add(text);
        _editor.Children.Add(ImageRow(() => q.Image, v => q.Image = v, 200));

        // Points and "several correct answers"
        var options = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        options.Children.Add(new TextBlock { Text = "النقاط:", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        foreach (var p in QuizQuestion.PointChoices)
        {
            var points = p;
            var radio = new RadioButton
            {
                Content = QuizText.Number(p), GroupName = "points" + q.Id, IsChecked = q.Points == p, FontSize = 14,
                Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            };
            radio.Checked += (_, _) =>
            {
                q.Points = points;
                RenameEntry(index);
                UpdateInfo(_path is null ? " — غير محفوظ" : "");
            };
            options.Children.Add(radio);
        }
        var multiple = new CheckBox
        {
            Content = "عدة إجابات صحيحة", IsChecked = q.Multiple, FontSize = 14, Margin = new Thickness(24, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "التلميذ يختار كل الإجابات الصحيحة بالمربعات. طريقة التنقيط في «إعدادات الاختبار».",
        };
        multiple.Click += (_, _) =>
        {
            q.Multiple = multiple.IsChecked == true;
            // Back to one correct answer: keep the first one ticked.
            if (!q.Multiple)
            {
                var first = q.Answers.FirstOrDefault(a => a.Correct) ?? q.Answers[0];
                foreach (var a in q.Answers) a.Correct = a == first;
            }
            RenameEntry(index);
            UpdateInfo(_path is null ? " — غير محفوظ" : "");
            Edit(q);
        };
        options.Children.Add(multiple);
        _editor.Children.Add(options);

        _editor.Children.Add(new TextBlock
        {
            Text = q.Multiple ? "الأجوبة (حدد كل الإجابات الصحيحة بالمربعات):" : "الأجوبة (اختر الجواب الصحيح بالدائرة):",
            FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6),
            Foreground = q.Multiple ? Orange : Brushes.Black,
        });
        foreach (var a in q.Answers)
        {
            var choice = a;
            ToggleButton correct;
            if (q.Multiple)
            {
                correct = new CheckBox { IsChecked = a.Correct, VerticalAlignment = VerticalAlignment.Center, ToolTip = "إجابة صحيحة" };
                correct.Checked += (_, _) => choice.Correct = true;
                correct.Unchecked += (_, _) => choice.Correct = false;
            }
            else
            {
                correct = new RadioButton { GroupName = "correct" + q.Id, IsChecked = a.Correct, VerticalAlignment = VerticalAlignment.Center, ToolTip = "الجواب الصحيح" };
                correct.Checked += (_, _) => { foreach (var other in q.Answers) other.Correct = other == choice; };
            }
            var box = new TextBox { Text = a.Text, FontSize = 15, Margin = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            box.TextChanged += (_, _) => choice.Text = box.Text;
            var remove = Small("×", (_, _) =>
            {
                if (q.Answers.Count <= 2) return;
                q.Answers.Remove(choice);
                if (!q.Answers.Any(x => x.Correct)) q.Answers[0].Correct = true;
                Edit(q);
            }, "حذف الجواب");
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            row.Children.Add(Docked(correct, Dock.Left));
            row.Children.Add(Docked(remove, Dock.Right));
            row.Children.Add(Docked(ImageRow(() => choice.Image, v => choice.Image = v, 60), Dock.Right));
            row.Children.Add(box);
            _editor.Children.Add(row);
        }
        if (q.Answers.Count < MaxAnswers)
        {
            var add = Small("+ جواب", (_, _) =>
            {
                q.Answers.Add(new QuizChoice());
                Edit(q);
            });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            _editor.Children.Add(add);
        }
    }

    /// <summary>Picture preview with "choose" / "remove" buttons.</summary>
    StackPanel ImageRow(Func<string?> get, Action<string?> set, double height)
    {
        var preview = new Image { Height = height, MaxWidth = height * 2, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0), FlowDirection = FlowDirection.LeftToRight };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        var choose = Small("صورة...", null);
        var remove = Small("بدون صورة", null);
        void Show()
        {
            preview.Source = QuizImages.Decode(get());
            preview.Visibility = preview.Source is null ? Visibility.Collapsed : Visibility.Visible;
            remove.Visibility = preview.Visibility;
        }
        choose.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "صور|*.jpg;*.jpeg;*.png;*.bmp;*.gif" };
            if (dlg.ShowDialog(this) != true) return;
            try { set(QuizImages.Load(dlg.FileName)); }
            catch (Exception ex) { Dialogs.Warn("تعذر فتح الصورة: " + ex.Message); }
            Show();
        };
        remove.Click += (_, _) => { set(null); Show(); };
        panel.Children.Add(preview);
        panel.Children.Add(choose);
        panel.Children.Add(remove);
        Show();
        return panel;
    }

    void AddQuestion()
    {
        int at = _current is null ? _quiz.Questions.Count : _quiz.Questions.IndexOf(_current) + 1;
        _quiz.Questions.Insert(at, NewQuestion());
        RefreshList(at);
    }

    void DeleteQuestion()
    {
        if (_current is null || _quiz.Questions.Count <= 1) return;
        int at = _quiz.Questions.IndexOf(_current);
        _quiz.Questions.RemoveAt(at);
        RefreshList(at);
    }

    void MoveQuestion(int delta)
    {
        if (_current is null) return;
        int from = _quiz.Questions.IndexOf(_current), to = from + delta;
        if (to < 0 || to >= _quiz.Questions.Count) return;
        _quiz.Questions.RemoveAt(from);
        _quiz.Questions.Insert(to, _current);
        RefreshList(to);
    }

    // ---------------------------------------------------------------- files

    string StartFolder => Directory.Exists(_settings.LastQuizFolder) ? _settings.LastQuizFolder! : QuizStore.Folder;

    /// <summary>Starts in the folder the teacher last opened a quiz from, else in the quiz folder.</summary>
    void Open()
    {
        var folder = StartFolder;
        var dlg = new OpenFileDialog { InitialDirectory = folder, Filter = "اختبارات|*.quiz" };
        if (_path is not null && Path.GetDirectoryName(_path) == folder) dlg.FileName = Path.GetFileName(_path);
        if (dlg.ShowDialog(this) != true) return;
        _settings.LastQuizFolder = Path.GetDirectoryName(dlg.FileName);
        if (TryLoad(dlg.FileName)) Remember();
        else _settings.Save();
    }

    /// <summary>Questions ticked in another quiz file, added after the question being edited (with new ids).</summary>
    void Import()
    {
        var dlg = new OpenFileDialog { InitialDirectory = StartFolder, Filter = "اختبارات|*.quiz", Title = "استيراد أسئلة من اختبار آخر" };
        if (dlg.ShowDialog(this) != true) return;
        Quiz other;
        try
        {
            other = QuizStore.Load(dlg.FileName);
        }
        catch (Exception ex)
        {
            Log.Error($"Quiz {dlg.FileName} could not be opened for import", ex);
            Dialogs.Warn("تعذر فتح الاختبار: " + ex.Message);
            return;
        }
        if (other.Questions.Count == 0)
        {
            Dialogs.Info("لا توجد أسئلة في هذا الملف.");
            return;
        }
        var picked = QuestionPicker.Pick(this, $"استيراد أسئلة من «{other.Title}»", other.Questions, "استيراد");
        if (picked is null) return;
        // A new quiz still holding its one empty question: the imported ones take its place.
        if (_quiz.Questions.Count == 1 && IsBlank(_quiz.Questions[0])) _quiz.Questions.Clear();
        int at = _current is null || !_quiz.Questions.Contains(_current) ? _quiz.Questions.Count : _quiz.Questions.IndexOf(_current) + 1;
        _quiz.Questions.InsertRange(at, picked.Select(q => q.Clone()));
        RefreshList(at);
        UpdateInfo($" — أُضيف {picked.Count} سؤال (غير محفوظ)");
    }

    /// <summary>Questions ticked in this quiz, saved as a quiz file of their own.</summary>
    void Export()
    {
        var picked = QuestionPicker.Pick(this, "تصدير أسئلة إلى ملف جديد", _quiz.Questions, "تصدير");
        if (picked is null) return;
        var dlg = new SaveFileDialog
        {
            InitialDirectory = QuizStore.Folder,
            FileName = QuizStore.SafeName(_quiz.Title, "quiz") + " - أسئلة مختارة.quiz",
            Filter = "اختبارات|*.quiz",
            Title = "تصدير أسئلة",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            QuizStore.Export(_quiz, picked, dlg.FileName);
            Dialogs.Info($"تم تصدير {picked.Count} سؤال إلى:\n{dlg.FileName}");
        }
        catch (Exception ex)
        {
            Dialogs.Warn("تعذر الحفظ: " + ex.Message);
        }
    }

    void OpenReports()
    {
        try
        {
            Directory.CreateDirectory(QuizReport.Root);
            Process.Start("explorer.exe", "\"" + QuizReport.Root + "\"");
        }
        catch (Exception ex)
        {
            Dialogs.Warn("تعذر فتح مجلد التقارير: " + ex.Message);
        }
    }

    void Remember()
    {
        _settings.LastQuizFile = _path;
        _settings.Save();
    }

    bool TryLoad(string path)
    {
        try
        {
            Load(QuizStore.Load(path), path);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Quiz {path} could not be opened", ex);
            Dialogs.Warn("تعذر فتح الاختبار: " + ex.Message);
            Load(NewQuiz(), null);
            return false;
        }
    }

    bool Save()
    {
        try
        {
            _path = QuizStore.Save(_quiz, _path);
            UpdateInfo(" — محفوظ");
            Remember();
            return true;
        }
        catch (Exception ex)
        {
            Dialogs.Warn("تعذر الحفظ: " + ex.Message);
            return false;
        }
    }

    bool ConfirmDiscard() => Dialogs.Confirm("سيُغلق الاختبار الحالي. هل حفظته؟\n\nنعم: متابعة    لا: رجوع");

    void Send()
    {
        var problem = _quiz.Problem();
        if (problem is not null)
        {
            Dialogs.Warn(problem);
            return;
        }
        var setup = QuizStartDialog.Ask(this, _quiz, _targets, _settings);
        if (setup is null) return;
        Save(); // always keep a copy of what the class received
        Result = _quiz;
        Setup = setup;
        DialogResult = true;
    }

    // ---------------------------------------------------------------- helpers

    static TextBlock Header(string text) => new() { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Padding = new Thickness(10, 3, 10, 3) };

    static Button Small(string text, RoutedEventHandler? click, string? tip = null)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(4, 2, 0, 2), ToolTip = tip };
        if (click is not null) b.Click += click;
        return b;
    }

    static UIElement Docked(UIElement e, Dock dock)
    {
        DockPanel.SetDock(e, dock);
        return e;
    }
}
