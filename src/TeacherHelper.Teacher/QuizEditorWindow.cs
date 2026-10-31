using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Writes / opens / saves a multiple-choice quiz (pictures allowed) and sends it to the class.</summary>
sealed class QuizEditorWindow : Window
{
    const int MaxAnswers = 6;
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8));

    readonly TeacherSettings _settings;
    Quiz _quiz = NewQuiz();
    string? _path;
    QuizQuestion? _current;
    bool _renaming;

    readonly TextBox _title = new() { FontSize = 16, Width = 320, Padding = new Thickness(4, 2, 4, 2) };
    readonly CheckBox _shuffle = new() { Content = "ترتيب الأجوبة عشوائي", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _showScore = new() { Content = "إظهار النتيجة للتلميذ في النهاية", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _duration = new() { Width = 46, Padding = new Thickness(4, 2, 4, 2), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly ListBox _list = new() { FontSize = 13 };
    readonly StackPanel _editor = new() { Margin = new Thickness(16) };
    readonly TextBlock _info = new() { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center };

    public QuizEditorWindow(Window owner, string targets, TeacherSettings settings)
    {
        Title = "منشئ الاختبارات";
        Owner = owner;
        _settings = settings;
        // Never larger than the screen (1024×768 projectors, small VMs): in RTL the cut-off side would be the start.
        Width = Math.Min(1100, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(760, SystemParameters.WorkArea.Height - 20);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF4));

        // --- top bar
        var newBtn = Small("جديد", (_, _) => { if (ConfirmDiscard()) Load(NewQuiz(), null); });
        var openBtn = Small("فتح...", (_, _) => Open());
        var saveBtn = Small("حفظ", (_, _) => Save());
        var sendBtn = new Button
        {
            Content = "إرسال إلى: " + targets,
            Padding = new Thickness(16, 6, 16, 6),
            Background = Accent,
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
        };
        sendBtn.Click += (_, _) => Send();
        var top = new DockPanel { Margin = new Thickness(12, 10, 12, 10) };
        top.Children.Add(Docked(sendBtn, Dock.Left));
        top.Children.Add(new WrapPanel // wraps on small screens instead of hiding the save / open buttons
        {
            Children =
            {
                new TextBlock { Text = "العنوان:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) },
                _title, _shuffle, _showScore,
                new TextBlock { Text = "المدة:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 6, 0) },
                _duration,
                new TextBlock { Text = "دقيقة (0 = بدون وقت)", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) },
                new Border { Width = 24 }, newBtn, openBtn, saveBtn,
            },
        });
        _title.TextChanged += (_, _) => _quiz.Title = _title.Text;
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

        // --- question list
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
        var side = new DockPanel { Width = 280, Margin = new Thickness(12, 0, 0, 12) };
        side.Children.Add(Docked(listButtons, Dock.Bottom));
        side.Children.Add(Docked(_info, Dock.Bottom));
        side.Children.Add(_list);

        var root = new DockPanel();
        root.Children.Add(Docked(new Border { Background = Brushes.White, BorderBrush = Brushes.Gainsboro, BorderThickness = new Thickness(0, 0, 0, 1), Child = top }, Dock.Top));
        root.Children.Add(Docked(side, Dock.Left));
        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border { Background = Brushes.White, Margin = new Thickness(12, 12, 12, 12), Child = _editor },
        });
        Content = root;

        // The quiz opened or saved last time (it may be in the teacher's own folder), else the newest saved one.
        QuizStore.Prepare();
        var last = File.Exists(_settings.LastQuizFile) ? _settings.LastQuizFile : QuizStore.List().FirstOrDefault();
        if (last is not null) TryLoad(last);
        else Load(_quiz, null);
    }

    /// <summary>Set when the teacher pressed "send" (the quiz to start).</summary>
    public Quiz? Result { get; private set; }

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

    void Load(Quiz quiz, string? path)
    {
        _quiz = quiz;
        _path = path;
        _title.Text = quiz.Title;
        _shuffle.IsChecked = quiz.ShuffleAnswers;
        _showScore.IsChecked = quiz.ShowScore;
        _duration.Text = quiz.DurationMinutes.ToString();
        if (_quiz.Questions.Count == 0) _quiz.Questions.Add(NewQuestion());
        RefreshList(0);
    }

    void RefreshList(int select)
    {
        _list.Items.Clear();
        for (int i = 0; i < _quiz.Questions.Count; i++) _list.Items.Add(ListText(i));
        _list.SelectedIndex = Math.Max(0, Math.Min(select, _quiz.Questions.Count - 1));
        _info.Text = $"{_quiz.Questions.Count} سؤال" + (_path is null ? " — غير محفوظ" : "");
    }

    string ListText(int i)
    {
        var q = _quiz.Questions[i];
        var text = q.Text.Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (text.Length == 0) text = q.Image is not null ? "(صورة)" : "(فارغ)";
        if (text.Length > 40) text = text.Substring(0, 40) + "…";
        return $"{i + 1}. {text}";
    }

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
            _renaming = true; // replacing the list entry must not rebuild this editor (focus would be lost)
            _list.Items[index] = ListText(index);
            _list.SelectedIndex = index;
            _renaming = false;
        };
        _editor.Children.Add(text);
        _editor.Children.Add(ImageRow(() => q.Image, v => q.Image = v, 200));

        _editor.Children.Add(new TextBlock
        {
            Text = "الأجوبة (اختر الجواب الصحيح بالدائرة):", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6),
        });
        foreach (var a in q.Answers)
        {
            var choice = a;
            var correct = new RadioButton { GroupName = "correct" + q.Id, IsChecked = a.Correct, VerticalAlignment = VerticalAlignment.Center, ToolTip = "الجواب الصحيح" };
            correct.Checked += (_, _) => { foreach (var other in q.Answers) other.Correct = other == choice; };
            var box = new TextBox { Text = a.Text, FontSize = 15, Margin = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            box.TextChanged += (_, _) => choice.Text = box.Text;
            var remove = Small("×", (_, _) =>
            {
                if (q.Answers.Count <= 2) return;
                q.Answers.Remove(choice);
                if (!q.Answers.Any(x => x.Correct)) q.Answers[0].Correct = true;
                Edit(q);
            });
            remove.ToolTip = "حذف الجواب";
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

    /// <summary>Starts in the folder the teacher last opened a quiz from, else in the quiz folder.</summary>
    void Open()
    {
        var folder = Directory.Exists(_settings.LastQuizFolder) ? _settings.LastQuizFolder : QuizStore.Folder;
        var dlg = new OpenFileDialog { InitialDirectory = folder, Filter = "اختبارات|*.quiz" };
        if (_path is not null && Path.GetDirectoryName(_path) == folder) dlg.FileName = Path.GetFileName(_path);
        if (dlg.ShowDialog(this) != true) return;
        _settings.LastQuizFolder = Path.GetDirectoryName(dlg.FileName);
        if (TryLoad(dlg.FileName)) Remember();
        else _settings.Save();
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
            _info.Text = $"{_quiz.Questions.Count} سؤال — محفوظ";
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
        Save(); // always keep a copy of what the class received
        Result = _quiz;
        DialogResult = true;
    }

    // ---------------------------------------------------------------- helpers

    static Button Small(string text, RoutedEventHandler? click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(4, 2, 0, 2) };
        if (click is not null) b.Click += click;
        return b;
    }

    static UIElement Docked(UIElement e, Dock dock)
    {
        DockPanel.SetDock(e, dock);
        return e;
    }
}
