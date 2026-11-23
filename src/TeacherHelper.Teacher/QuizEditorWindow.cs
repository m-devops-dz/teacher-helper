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
    readonly CheckBox _shuffleQuestions = new() { Content = "ترتيب الأسئلة عشوائي (يختلف من حاسوب لآخر)", Margin = new Thickness(0, 4, 0, 4) };
    readonly CheckBox _shuffle = new() { Content = "ترتيب الأجوبة عشوائي (يختلف من حاسوب لآخر)", Margin = new Thickness(0, 4, 0, 4) };
    readonly CheckBox _showScore = new() { Content = "إظهار النتيجة للتلميذ في النهاية", Margin = new Thickness(0, 4, 0, 4) };
    readonly CheckBox _prefillName = new() { Content = "كتابة اسم التلميذ تلقائياً (من قائمة القسم) ليؤكده فقط", Margin = new Thickness(0, 4, 0, 4) };
    readonly TextBox _duration = new() { Width = 54, Padding = new Thickness(4, 2, 4, 2), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly RadioButton _missingZero = Choice("missing", "لا تُحتسب النقطة (0)");
    readonly RadioButton _missingHalf = Choice("missing", "تُحتسب نصف العلامة");
    readonly RadioButton _wrongHalf = Choice("wrong", "تُحتسب نصف العلامة");
    readonly RadioButton _wrongZero = Choice("wrong", "لا تُحتسب العلامة (0)");
    readonly RadioButton _partsShare = Choice("parts", "جزء من العلامة لكل جزء صحيح");
    readonly RadioButton _partsAll = Choice("parts", "العلامة كاملة أو صفر");
    readonly TextBlock _totals = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Accent, Margin = new Thickness(0, 4, 0, 0) };

    readonly IReadOnlyList<StudentItem> _targetPcs;

    public QuizEditorWindow(Window owner, string targets, TeacherSettings settings, IReadOnlyList<StudentItem>? targetPcs = null)
    {
        _targetPcs = targetPcs ?? new List<StudentItem>();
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
                Small("معاينة", (_, _) => QuizPreview.Show(this, _quiz, _current, PreviewFont), "الاختبار كما يراه التلميذ على شاشته، من السؤال المعروض (لا يُرسل شيء)"),
                new Border { Width = 12 },
                Small("استيراد أسئلة...", (_, _) => Import(), "إضافة أسئلة من اختبار آخر إلى هذا الاختبار"),
                Small("أسئلة من الذكاء الاصطناعي...", (_, _) => ImportAi(), "ChatGPT أو Claude ينشئ أسئلة من درسك (نص أو ملف Word) وتضيفها هنا"),
                Small("تصدير أسئلة...", (_, _) => Export(), "حفظ بعض أسئلة هذا الاختبار في ملف جديد"),
                Small("التقارير السابقة", (_, _) => OpenReports(), "التقارير المحفوظة تلقائياً: PDF لكل تلميذ (A4)، صورة القسم، ملف Excel"),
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
        _shuffleQuestions.IsChecked = quiz.ShuffleQuestions;
        _showScore.IsChecked = quiz.ShowScore;
        _prefillName.IsChecked = quiz.PrefillName;
        _duration.Text = quiz.DurationMinutes.ToString();
        (quiz.HalfIfMissing ? _missingHalf : _missingZero).IsChecked = true;
        (quiz.HalfIfWrong ? _wrongHalf : _wrongZero).IsChecked = true;
        (quiz.AllOrNothing ? _partsAll : _partsShare).IsChecked = true;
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
        if (q.Multiple && q.Kind == QuizKind.Choice) tags += "  ☑";
        if (q.Kind == QuizKind.Order) tags += "  [ترتيب]";
        if (q.Kind == QuizKind.Gaps) tags += "  [فراغات]";
        if (!string.IsNullOrWhiteSpace(q.ImageHint) && q.Image is null) tags += "  [صورة؟]";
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
        _shuffleQuestions.Checked += (_, _) => _quiz.ShuffleQuestions = true;
        _shuffleQuestions.Unchecked += (_, _) => _quiz.ShuffleQuestions = false;
        _shuffle.Checked += (_, _) => _quiz.ShuffleAnswers = true;
        _shuffle.Unchecked += (_, _) => _quiz.ShuffleAnswers = false;
        _showScore.Checked += (_, _) => _quiz.ShowScore = true;
        _showScore.Unchecked += (_, _) => _quiz.ShowScore = false;
        _prefillName.Checked += (_, _) => _quiz.PrefillName = true;
        _prefillName.Unchecked += (_, _) => _quiz.PrefillName = false;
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
        _partsShare.Checked += (_, _) => { if (!_loading) _quiz.AllOrNothing = false; };
        _partsAll.Checked += (_, _) => { if (!_loading) _quiz.AllOrNothing = true; };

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
        page.Children.Add(_shuffleQuestions);
        page.Children.Add(_shuffle);
        page.Children.Add(_showScore);
        page.Children.Add(_prefillName);
        page.Children.Add(Note("بدون ترتيب عشوائي تظهر الأسئلة بترتيبها هنا. يُطلب نوع الاختبار (فرض، امتحان، نشاط) والقسم والفوج وحجم الخط عند الإرسال."));

        page.Children.Add(Section("الأسئلة ذات عدة إجابات صحيحة"));
        page.Children.Add(Question("إذا اختار التلميذ بعض الإجابات الصحيحة فقط (نسي إجابة صحيحة) دون أي إجابة خاطئة:"));
        page.Children.Add(Row(_missingZero, _missingHalf));
        page.Children.Add(Question("إذا اختار كل الإجابات الصحيحة وأضاف معها إجابة خاطئة:"));
        page.Children.Add(Row(_wrongHalf, _wrongZero));
        page.Children.Add(Note("كل الإجابات الصحيحة ولا شيء غيرها: العلامة كاملة. نسيان إجابة صحيحة وإضافة خاطئة معاً، أو اختيار كل الأجوبة: صفر. " +
                               "الأسئلة ذات الإجابة الواحدة: العلامة كاملة أو صفر."));

        page.Children.Add(Section("أسئلة الترتيب وملء الفراغات"));
        page.Children.Add(Question("إذا كان الجواب صحيحاً في جزء منه فقط:"));
        page.Children.Add(Row(_partsShare, _partsAll));
        page.Children.Add(Note("الترتيب: كل رابط صحيح جزءٌ صحيح: بداية القائمة ← العنصر الأول، كل عنصر ← الذي يليه، العنصر الأخير ← النهاية " +
                               "(5 عناصر = 6 روابط؛ خطأ واحد، تبديل عنصرين متجاورين أو نقل عنصر، = نصف العلامة تقريباً؛ الترتيب المعكوس = 0). " +
                               "الفراغات: كل فراغ فيه البطاقة الصحيحة جزءٌ صحيح. العلامة الجزئية تُدوَّر نحو الأسفل إلى ربع نقطة " +
                               "(مثلاً 3 فراغات صحيحة من 4 في سؤال بنقطتين = 1.5)."));

        page.Children.Add(Section("النقاط"));
        page.Children.Add(Note("نقاط كل سؤال (0.5 أو 1 أو 1.5 أو 2، أو عدد آخر) تُختار في صفحة السؤال. التقرير يعطي النتيجة على المجموع وعلى 20."));
        page.Children.Add(_totals);

        // Not a setting of the quiz file: of this teacher's reports.
        page.Children.Add(Section("التقرير"));
        var pictures = new CheckBox
        {
            Content = "حفظ صورة طويلة (PNG) لكل تلميذ أيضاً", IsChecked = _settings.QuizReportPictures, Margin = new Thickness(0, 4, 0, 4),
            ToolTip = "مع ملف PDF. الصورة يصعب طبعها إذا كثرت الأسئلة.",
        };
        pictures.Click += (_, _) =>
        {
            _settings.QuizReportPictures = pictures.IsChecked == true;
            _settings.Save();
        };
        page.Children.Add(pictures);
        page.Children.Add(Note("يُحفظ لكل تلميذ ملف PDF جاهز للطباعة على ورق A4 (الأسئلة في عمودين)، يُرسم مرة واحدة عند تسليمه. " +
                               "يسري هذا الخيار على الاختبارات القادمة."));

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

    sealed class KindChoice
    {
        public KindChoice(QuizKind kind, string text, string tip) { Kind = kind; Text = text; Tip = tip; }
        public QuizKind Kind { get; }
        public string Text { get; }
        public string Tip { get; }
    }

    static readonly KindChoice[] Kinds =
    {
        new(QuizKind.Choice, "اختيار من متعدد", "جواب صحيح واحد أو عدة أجوبة صحيحة"),
        new(QuizKind.Order, "ترتيب", "التلميذ يرتب الجمل أو الصور بالسحب (تصله مخلوطة)"),
        new(QuizKind.Gaps, "ملء الفراغات بالسحب", "التلميذ يسحب كلمات أو صوراً (أيقونات Excel وWord وScratch...) إلى مكانها في نص أو على صورة"),
    };

    void Edit(QuizQuestion q)
    {
        _current = q;
        _editor.Children.Clear();
        int index = _quiz.Questions.IndexOf(q);
        bool gaps = q.Kind == QuizKind.Gaps, textGaps = gaps && !q.GapsOnImage;

        var head = new DockPanel();
        var preview = Small("معاينة كما يراه التلميذ", (_, _) => QuizPreview.Show(this, _quiz, q, PreviewFont),
            "هذا السؤال على شاشة التلميذ كما سيظهر له تماماً؛ جرّب الإجابة (لا يُرسل شيء)");
        preview.Background = Accent;
        preview.Foreground = Brushes.White;
        preview.FontWeight = FontWeights.SemiBold;
        preview.Padding = new Thickness(14, 4, 14, 5);
        head.Children.Add(Docked(preview, Dock.Right));
        head.Children.Add(new TextBlock { Text = $"السؤال {index + 1}", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Accent, VerticalAlignment = VerticalAlignment.Center });
        _editor.Children.Add(head);

        // Kind of question
        var kinds = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        kinds.Children.Add(new TextBlock { Text = "نوع السؤال:", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        foreach (var k in Kinds)
        {
            var kind = k.Kind;
            var radio = new RadioButton
            {
                Content = k.Text, ToolTip = k.Tip, GroupName = "kind" + q.Id, IsChecked = q.Kind == kind, FontSize = 14,
                Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            };
            radio.Click += (_, _) =>
            {
                if (q.Kind == kind) return;
                SetKind(q, kind);
                RenameEntry(index);
                UpdateInfo(_path is null ? " — غير محفوظ" : "");
                Edit(q);
            };
            kinds.Children.Add(radio);
        }
        _editor.Children.Add(kinds);

        if (gaps)
        {
            var mode = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
            mode.Children.Add(new TextBlock { Text = "مكان الفراغات:", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            foreach (var onImage in new[] { false, true })
            {
                var value = onImage;
                var radio = new RadioButton
                {
                    Content = onImage ? "على صورة (مثلاً: شريط أدوات Excel)" : "داخل نص", GroupName = "gapmode" + q.Id, IsChecked = q.GapsOnImage == onImage,
                    FontSize = 14, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                };
                radio.Click += (_, _) =>
                {
                    if (q.GapsOnImage == value) return;
                    q.GapsOnImage = value;
                    Edit(q);
                };
                mode.Children.Add(radio);
            }
            _editor.Children.Add(mode);
            if (q.GapsOnImage)
            {
                var keep = new CheckBox
                {
                    Content = "إبقاء الأزرار ظاهرة: يرى التلميذ الزر ويضع عليه اسمه (يعرف دوره لا مكانه)", IsChecked = q.GapsKeepPicture,
                    FontSize = 14, Margin = new Thickness(0, 2, 0, 4), VerticalContentAlignment = VerticalAlignment.Center,
                    ToolTip = "بدون هذا الخيار يُغطّى كل فراغ بمربع أبيض، فيتذكر التلميذ مكان الزر.",
                };
                keep.Click += (_, _) =>
                {
                    q.GapsKeepPicture = keep.IsChecked == true;
                    Edit(q); // the hint follows
                };
                _editor.Children.Add(keep);
            }
        }

        _editor.Children.Add(Hint(q.Kind switch
        {
            QuizKind.Order => "اكتب التعليمة (مثلاً: رتّب خطوات حفظ ملف). العناصر تُكتب أسفله بالترتيب الصحيح.",
            _ => "",
        }));
        if (gaps)
            _editor.Children.Add(Step(textGaps ? "① اكتب الجملة كاملة بكل كلماتها (الكلمات التي ستصبح فراغات أيضاً):"
                : q.GapsKeepPicture ? "① اكتب التعليمة للتلميذ (مثلاً: ضع اسم كل زر عليه):"
                : "① اكتب التعليمة للتلميذ (مثلاً: اسحب كل زر إلى مكانه):"));

        StackPanel? cards = null;
        var sentence = new Border(); // text gaps: the sentence as the student reads it, with the right answer in each gap
        void Changed() // a card's word or picture changed
        {
            if (textGaps) sentence.Child = Sentence(q);
        }
        var gapsNow = string.Join(",", q.GapNumbers());
        var text = new TextBox { Text = q.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, FontSize = 16, Margin = new Thickness(0, 6, 0, 6) };
        text.TextChanged += (_, _) =>
        {
            q.Text = text.Text;
            RenameEntry(index);
            if (!textGaps || cards is null) return;
            Changed();
            var now = string.Join(",", q.GapNumbers());
            if (now == gapsNow) return;
            gapsNow = now;
            FillCards(q, cards, Changed); // the gaps' answers follow the text
        };
        _editor.Children.Add(text);
        if (textGaps)
        {
            _editor.Children.Add(Step("② حدد بالفأرة كلمة (أو كلمات) في الجملة، ثم اضغط:"));
            var make = Small("اجعل المحدد فراغاً", (_, _) => MakeTextGap(q, text, word: true), "الكلمة أو الكلمات المحددة تصبح فراغاً، وتصير هي جوابه");
            make.FontWeight = FontWeights.SemiBold;
            make.BorderBrush = Orange;
            _editor.Children.Add(new WrapPanel
            {
                Children =
                {
                    make,
                    Small("فراغ تملؤه صورة", (_, _) => MakeTextGap(q, text, word: false), "فراغ مكان المؤشر، جوابه صورة (أيقونة تلتقطها من الشاشة)"),
                    new TextBlock
                    {
                        Text = "(يُكتب الفراغ في النص هكذا: [1]، [2]...)", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(10, 0, 0, 0),
                    },
                },
            });
            sentence.Child = Sentence(q);
            sentence.Margin = new Thickness(0, 8, 0, 0);
            _editor.Children.Add(sentence);
        }
        // Picture suggested by the AI assistant, until one is added
        if (!string.IsNullOrWhiteSpace(q.ImageHint) && q.Image is null)
        {
            var hint = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xFD, 0xF0, 0xD9)), BorderBrush = Orange, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 4, 0, 2),
            };
            var line = new DockPanel();
            line.Children.Add(Docked(Small("تجاهل", (_, _) => { q.ImageHint = null; RenameEntry(index); Edit(q); }, "حذف هذه الملاحظة"), Dock.Right));
            line.Children.Add(new TextBlock { Text = "صورة مقترحة: " + q.ImageHint, Foreground = Orange, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            hint.Child = line;
            _editor.Children.Add(hint);
        }
        void PictureChanged()
        {
            if (q.Image is not null && q.ImageHint is not null)
            {
                q.ImageHint = null;
                RenameEntry(index);
                Edit(q);
            }
        }
        if (gaps && q.GapsOnImage)
        {
            _editor.Children.Add(Step("② اختر صورة أو التقطها من الشاشة، ثم ارسم بالفأرة مستطيلاً حول كل زر أو كلمة يصبح فراغاً:"));
            _editor.Children.Add(GapPicture(q));
        }
        else _editor.Children.Add(ImageRow(() => q.Image, v => q.Image = v, 200, PictureChanged));

        // Points and "several correct answers"
        var options = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        options.Children.Add(new TextBlock { Text = "النقاط:", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        bool custom = !QuizQuestion.PointChoices.Contains(q.Points);
        var other = new TextBox
        {
            Text = custom ? QuizText.Number(q.Points) : "", Width = 52, FontSize = 14, Padding = new Thickness(2, 1, 2, 1),
            VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            ToolTip = "نقاط أخرى، مثلاً 4.5 أو 0.75 (بأرباع النقطة)",
        };
        var radios = new List<RadioButton>();
        bool settingRadio = false;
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
                if (settingRadio) return;
                q.Points = points;
                other.Text = "";
                other.Background = Brushes.White;
                RenameEntry(index);
                UpdateInfo(_path is null ? " — غير محفوظ" : "");
            };
            radios.Add(radio);
            options.Children.Add(radio);
        }
        options.Children.Add(new TextBlock { Text = "أخرى:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        other.TextChanged += (_, _) =>
        {
            if (other.Text.Trim().Length == 0)
            {
                other.Background = Brushes.White;
                return;
            }
            if (QuizQuestion.ParsePoints(other.Text) is not { } value)
            {
                other.Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xE6, 0xE5));
                return;
            }
            other.Background = Brushes.White;
            if (q.Points == value) return;
            q.Points = value;
            settingRadio = true;
            foreach (var r in radios) r.IsChecked = QuizQuestion.PointChoices.Contains(value) && (string)r.Content == QuizText.Number(value);
            settingRadio = false;
            RenameEntry(index);
            UpdateInfo(_path is null ? " — غير محفوظ" : "");
        };
        options.Children.Add(other);
        if (q.Kind == QuizKind.Choice)
        {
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
        }
        _editor.Children.Add(options);

        switch (q.Kind)
        {
            case QuizKind.Order:
                OrderItems(q);
                break;
            case QuizKind.Gaps:
                cards = new StackPanel();
                FillCards(q, cards, Changed);
                _editor.Children.Add(cards);
                break;
            default:
                ChoiceAnswers(q);
                break;
        }
    }

    /// <summary>The text size of the last quiz sent: the preview looks like the students' screens.</summary>
    int PreviewFont => _settings.LastQuizSetup?.FontPercent ?? 100;

    /// <summary>A numbered step of the gaps editor.</summary>
    static TextBlock Step(string text) => new()
    {
        Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4), TextWrapping = TextWrapping.Wrap,
    };

    static TextBlock Hint(string text) => new()
    {
        Text = text, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible,
    };

    /// <summary>Another kind: the text and picture stay; the answers are made to fit.</summary>
    static void SetKind(QuizQuestion q, QuizKind kind)
    {
        q.Kind = kind;
        if (kind == QuizKind.Choice)
        {
            foreach (var a in q.Answers) a.Gap = 0;
            while (q.Answers.Count < 4) q.Answers.Add(new QuizChoice());
            if (q.Multiple && !q.Answers.Any(a => a.Correct)) q.Answers[0].Correct = true;
            if (!q.Multiple)
            {
                var first = q.Answers.FirstOrDefault(a => a.Correct) ?? q.Answers[0];
                foreach (var a in q.Answers) a.Correct = a == first;
            }
            return;
        }
        q.Multiple = false;
        if (kind == QuizKind.Order)
        {
            while (q.Answers.Count < 3) q.Answers.Add(new QuizChoice());
        }
        else q.Answers.RemoveAll(a => IsBlank(a) && a.Gap == 0);
    }

    static bool IsBlank(QuizChoice a) => string.IsNullOrWhiteSpace(a.Text) && a.Image is null;

    void ChoiceAnswers(QuizQuestion q)
    {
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

    /// <summary>The items in the right order; the students get them mixed.</summary>
    void OrderItems(QuizQuestion q)
    {
        _editor.Children.Add(new TextBlock
        {
            Text = "العناصر بالترتيب الصحيح (يراها التلميذ مخلوطة ويرتبها بالسحب):",
            FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6),
        });
        for (int i = 0; i < q.Answers.Count; i++)
        {
            var item = q.Answers[i];
            int at = i;
            var number = new TextBlock { Text = (i + 1) + ".", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Accent, Width = 26, VerticalAlignment = VerticalAlignment.Center };
            var box = new TextBox { Text = item.Text, FontSize = 15, Margin = new Thickness(4, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            box.TextChanged += (_, _) => item.Text = box.Text;
            void Move(int delta)
            {
                int to = at + delta;
                if (to < 0 || to >= q.Answers.Count) return;
                q.Answers.RemoveAt(at);
                q.Answers.Insert(to, item);
                Edit(q);
            }
            var up = Small("▲", (_, _) => Move(-1), "للأعلى");
            up.IsEnabled = i > 0;
            var down = Small("▼", (_, _) => Move(1), "للأسفل");
            down.IsEnabled = i < q.Answers.Count - 1;
            var remove = Small("×", (_, _) =>
            {
                if (q.Answers.Count <= 2) return;
                q.Answers.Remove(item);
                Edit(q);
            }, "حذف العنصر");
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            row.Children.Add(Docked(number, Dock.Left));
            row.Children.Add(Docked(remove, Dock.Right));
            row.Children.Add(Docked(down, Dock.Right));
            row.Children.Add(Docked(up, Dock.Right));
            row.Children.Add(Docked(ImageRow(() => item.Image, v => item.Image = v, 60), Dock.Right));
            row.Children.Add(box);
            _editor.Children.Add(row);
        }
        if (q.Answers.Count < QuizQuestion.MaxItems)
        {
            var add = Small("+ عنصر", (_, _) =>
            {
                q.Answers.Add(new QuizChoice());
                Edit(q);
            });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            _editor.Children.Add(add);
        }
    }

    /// <summary>
    /// The answers of a gaps question: first one card per gap (the word and / or picture that goes there; each gap
    /// gets its card at once), then the extra cards that fit nowhere. Cards of a gap taken out of the text are shown
    /// apart, to keep or delete.
    /// </summary>
    void FillCards(QuizQuestion q, StackPanel host, Action changed)
    {
        host.Children.Clear();
        var gaps = q.GapNumbers();
        foreach (var g in gaps)
            if (!q.Answers.Any(a => a.Gap == g)) q.Answers.Add(new QuizChoice { Gap = g });
        void Again()
        {
            FillCards(q, host, changed);
            changed();
        }

        host.Children.Add(Step("③ جواب كل فراغ: الكلمة أو الصورة الصحيحة (يجدها التلميذ بطاقةً يسحبها إلى الفراغ):"));
        if (gaps.Count == 0)
            host.Children.Add(Hint(q.GapsOnImage ? "لا يوجد فراغ بعد: ارسم مستطيلاً على الصورة." : "لا يوجد فراغ بعد: حدد كلمة في الجملة واضغط «اجعل المحدد فراغاً»."));
        foreach (var g in gaps)
        {
            int gap = g;
            foreach (var card in q.Answers.Where(a => a.Gap == gap).ToList()) // one, unless the file was edited by hand
            {
                var remove = Small("إلغاء الفراغ", (_, _) => RemoveGap(q, gap), q.GapsOnImage ? "حذف هذا الفراغ من الصورة" : "تعود الكلمة إلى مكانها في الجملة");
                host.Children.Add(CardRow(card, Badge("الفراغ " + gap, Orange), remove, changed));
            }
        }
        foreach (var lost in q.Answers.Where(a => a.Gap != 0 && !gaps.Contains(a.Gap)).ToList())
        {
            var card = lost;
            var keep = Small("اجعلها زائدة", (_, _) => { card.Gap = 0; Again(); }, "تبقى بطاقة للتمويه");
            var remove = Small("×", (_, _) => { q.Answers.Remove(card); Again(); }, "حذف البطاقة");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { keep, remove } };
            host.Children.Add(CardRow(card, Badge($"الفراغ {card.Gap} محذوف", Brushes.IndianRed), buttons, changed));
        }

        host.Children.Add(Step("④ بطاقات زائدة للتمويه (اختياري): كلمات أو صور لا مكان لها، تصعّب التخمين:"));
        foreach (var extra in q.Answers.Where(a => a.Gap == 0).ToList())
        {
            var card = extra;
            host.Children.Add(CardRow(card, Badge("زائدة", Brushes.Gray), Small("×", (_, _) => { q.Answers.Remove(card); Again(); }, "حذف البطاقة"), changed));
        }
        if (q.Answers.Count < QuizQuestion.MaxCards)
        {
            var add = Small("+ بطاقة زائدة", (_, _) =>
            {
                q.Answers.Add(new QuizChoice());
                Again();
            });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            host.Children.Add(add);
        }
        host.Children.Add(Hint($"الحد: {QuizQuestion.MaxGaps} فراغات و{QuizQuestion.MaxCards} بطاقات في السؤال (مع الزائدة). " +
                               "اضغط «معاينة كما يراه التلميذ» أعلاه لتجرب السؤال."));
    }

    /// <summary>A card: its badge (which gap, or extra), the word, the picture buttons, and what removes it.</summary>
    DockPanel CardRow(QuizChoice card, UIElement badge, UIElement remove, Action changed)
    {
        var box = new TextBox
        {
            Text = card.Text, FontSize = 15, Margin = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "الكلمة (أو اتركها فارغة واستعمل صورة)",
        };
        box.TextChanged += (_, _) =>
        {
            card.Text = box.Text;
            changed();
        };
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        row.Children.Add(Docked(badge, Dock.Left));
        row.Children.Add(Docked(remove, Dock.Right));
        row.Children.Add(Docked(ImageRow(() => card.Image, v => card.Image = v, 40, changed), Dock.Right));
        row.Children.Add(box);
        return row;
    }

    static Border Badge(string text, Brush back) => new()
    {
        Background = back, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 2, 10, 3), MinWidth = 96, VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
    };

    /// <summary>A gap out: in a text its word goes back in its place; on the picture the box goes. Its card goes too.</summary>
    void RemoveGap(QuizQuestion q, int gap)
    {
        var card = q.Answers.FirstOrDefault(a => a.Gap == gap);
        if (q.GapsOnImage) q.Gaps.RemoveAll(g => g.Number == gap);
        else q.Text = q.Text.Replace($"[{gap}]", card is null || string.IsNullOrWhiteSpace(card.Text) ? "" : card.Text.Trim());
        q.Answers.RemoveAll(a => a.Gap == gap);
        RenameEntry(_quiz.Questions.IndexOf(q));
        Edit(q);
    }

    /// <summary>The sentence as the student reads it: each gap a box with its number, and here its right answer in green.</summary>
    static UIElement Sentence(QuizQuestion q)
    {
        var line = new TextBlock { FontSize = 16, TextWrapping = TextWrapping.Wrap, LineHeight = 34 };
        int last = 0;
        var text = q.Text ?? "";
        foreach (System.Text.RegularExpressions.Match m in QuizKinds.Marker.Matches(text))
        {
            if (m.Index > last) line.Inlines.Add(new System.Windows.Documents.Run(text.Substring(last, m.Index - last)));
            int gap = m.Groups[1].Value[0] - '0';
            var card = q.Answers.FirstOrDefault(a => a.Gap == gap);
            bool empty = card is null || (string.IsNullOrWhiteSpace(card.Text) && card.Image is null);
            var inside = new StackPanel { Orientation = Orientation.Horizontal };
            inside.Children.Add(new Border
            {
                Background = Orange, CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = gap.ToString(), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold },
            });
            if (QuizImages.Decode(card?.Image) is { } img)
                inside.Children.Add(new Image { Source = img, Height = 22, Stretch = Stretch.Uniform, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 0, 4, 0) });
            inside.Children.Add(new TextBlock
            {
                Text = empty ? "؟ بدون جواب" : card!.Text.Trim(), Foreground = empty ? Brushes.IndianRed : Brushes.SeaGreen,
                FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            });
            line.Inlines.Add(new System.Windows.Documents.InlineUIContainer(new Border
            {
                BorderBrush = Orange, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6), Background = Brushes.White,
                Padding = new Thickness(6, 1, 8, 2), Margin = new Thickness(2, 0, 2, 0), Child = inside,
            }) { BaselineAlignment = BaselineAlignment.Center });
            last = m.Index + m.Length;
        }
        if (last < text.Length) line.Inlines.Add(new System.Windows.Documents.Run(text.Substring(last)));
        var panel = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "الجملة بفراغاتها (الجواب الصحيح بالأخضر؛ التلميذ يرى الفراغ فارغاً):", Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 4) },
                line,
            },
        };
        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xFD, 0xF7, 0xEC)), BorderBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0xD9, 0xB0)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 8), Child = panel,
        };
    }

    /// <summary>The lowest gap number free in the question (also not held by a card of a gap deleted from the text).</summary>
    static int? FreeGap(QuizQuestion q)
    {
        var used = q.GapNumbers();
        if (used.Count >= QuizQuestion.MaxGaps)
        {
            Dialogs.Info($"{QuizQuestion.MaxGaps} فراغات على الأكثر في السؤال.");
            return null;
        }
        for (int n = 1; n <= 9; n++)
            if (!used.Contains(n) && !q.Answers.Any(a => a.Gap == n)) return n;
        Dialogs.Info("احذف البطاقات المرتبطة بفراغات غير موجودة أولاً.");
        return null;
    }

    /// <summary>A card for a new gap: an empty extra card if there is one (a new question has some), else a new one.</summary>
    static QuizChoice CardFor(QuizQuestion q, int gap)
    {
        var card = q.Answers.FirstOrDefault(a => a.Gap == 0 && IsBlank(a));
        if (card is null)
        {
            card = new QuizChoice();
            q.Answers.Add(card);
        }
        card.Gap = gap;
        return card;
    }

    /// <summary>The selected words become gap [n] with their card, or (<paramref name="word"/> false) an empty gap at the caret for a picture.</summary>
    void MakeTextGap(QuizQuestion q, TextBox text, bool word)
    {
        int start = text.SelectionStart, length = text.SelectionLength;
        var picked = text.SelectedText;
        // Spaces selected around the word stay in the text.
        while (length > 0 && char.IsWhiteSpace(picked[0])) { start++; length--; picked = picked.Substring(1); }
        while (length > 0 && char.IsWhiteSpace(picked[picked.Length - 1])) { length--; picked = picked.Substring(0, picked.Length - 1); }
        if (word && length == 0)
        {
            Dialogs.Info("حدد بالفأرة الكلمة (أو الكلمات) التي تصبح فراغاً، ثم اضغط الزر.");
            text.Focus();
            return;
        }
        if (picked.Contains("[") || picked.Contains("]"))
        {
            Dialogs.Info("التحديد يحتوي فراغاً آخر.");
            return;
        }
        if (FreeGap(q) is not { } n) return;
        var card = CardFor(q, n);
        card.Text = word ? picked : "";
        var marker = $"[{n}]";
        var value = text.Text;
        if (!word)
        {
            length = 0;
            if (start > 0 && !char.IsWhiteSpace(value[start - 1])) marker = " " + marker;
            if (start < value.Length && !char.IsWhiteSpace(value[start])) marker += " ";
        }
        text.Text = value.Remove(start, length).Insert(start, marker); // the cards follow (TextChanged)
        text.Focus();
        text.CaretIndex = start + marker.Length;
        if (!word) Dialogs.Info($"أُضيف الفراغ {n.ToString()}. أضف صورته في بطاقته أسفله («صورة...» أو «التقاط»).");
    }

    /// <summary>
    /// The picture with its gaps: the teacher draws a rectangle around a button or a word; it becomes a gap, and what
    /// was inside becomes its card (the students see the spot covered).
    /// </summary>
    UIElement GapPicture(QuizQuestion q)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        panel.Children.Add(ImageRow(() => q.Image, v => q.Image = v, 0, () => Edit(q), preview: false));
        var img = QuizImages.Decode(q.Image);
        if (img is null)
        {
            panel.Children.Add(Hint("اختر صورة أو التقط جزءاً من الشاشة (مثلاً شريط أدوات Excel أو Word، أو مقطع Scratch)."));
            return panel;
        }
        panel.Children.Add(Hint("ارسم بالفأرة مستطيلاً حول كل زر أو كلمة: يصبح فراغاً يغطيه مربع أبيض عند التلميذ، وما بداخله يصير بطاقته تلقائياً. " +
                                "يمكنك بعدها تغيير البطاقة (كلمة بدل الصورة) أو إضافة بطاقات زائدة."));
        double scale = Math.Min(2, Math.Min(640.0 / img.PixelWidth, 420.0 / img.PixelHeight));
        double w = img.PixelWidth * scale, h = img.PixelHeight * scale;
        var canvas = new Canvas { Width = w, Height = h, Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Cross, ClipToBounds = true };
        canvas.Children.Add(new Image { Source = img, Width = w, Height = h, Stretch = Stretch.Fill });
        foreach (var g in q.Gaps)
        {
            var gap = g;
            var box = new Border
            {
                Width = Math.Max(4, g.W * w), Height = Math.Max(4, g.H * h), BorderBrush = Orange, BorderThickness = new Thickness(2),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0xC7, 0x7C, 0x0E)),
            };
            Canvas.SetLeft(box, g.X * w);
            Canvas.SetTop(box, g.Y * h);
            canvas.Children.Add(box);
            var tag = new Border
            {
                Background = Orange, CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 3, 1), Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "حذف هذا الفراغ وبطاقته",
                Child = new TextBlock { Text = g.Number + " ×", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold },
            };
            tag.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                q.Gaps.Remove(gap);
                q.Answers.RemoveAll(a => a.Gap == gap.Number);
                Edit(q);
            };
            Canvas.SetLeft(tag, g.X * w);
            Canvas.SetTop(tag, Math.Max(0, g.Y * h - 16));
            canvas.Children.Add(tag);
        }
        var rubber = new System.Windows.Shapes.Rectangle { Stroke = Accent, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3, 2 }, Visibility = Visibility.Collapsed };
        canvas.Children.Add(rubber);
        Point? start = null;
        Rect Area(Point a, Point b)
        {
            var r = new Rect(a, b);
            r.Intersect(new Rect(0, 0, w, h));
            return r.IsEmpty ? new Rect() : r;
        }
        canvas.MouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(canvas);
            canvas.CaptureMouse();
        };
        canvas.MouseMove += (_, e) =>
        {
            if (start is not { } s) return;
            var r = Area(s, e.GetPosition(canvas));
            Canvas.SetLeft(rubber, r.X);
            Canvas.SetTop(rubber, r.Y);
            rubber.Width = r.Width;
            rubber.Height = r.Height;
            rubber.Visibility = Visibility.Visible;
        };
        canvas.MouseLeftButtonUp += (_, e) =>
        {
            if (start is not { } s) return;
            start = null;
            canvas.ReleaseMouseCapture();
            rubber.Visibility = Visibility.Collapsed;
            var r = Area(s, e.GetPosition(canvas));
            if (r.Width < 6 || r.Height < 6) return;
            if (FreeGap(q) is not { } n) return;
            var gap = new QuizGap { Number = n, X = r.X / w, Y = r.Y / h, W = r.Width / w, H = r.Height / h };
            q.Gaps.Add(gap);
            q.Gaps.Sort((a, b) => a.Number.CompareTo(b.Number));
            CardFor(q, n).Image = QuizImages.Crop(q.Image, gap.X, gap.Y, gap.W, gap.H);
            Edit(q);
        };
        // Coordinates from the left, whatever the window's direction.
        panel.Children.Add(new Border
        {
            BorderBrush = Brushes.Gainsboro, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0), FlowDirection = FlowDirection.LeftToRight, Child = canvas,
        });
        return panel;
    }

    /// <summary>
    /// Picture preview with "choose" / "capture from the screen" / "remove" buttons. <paramref name="changed"/>: after
    /// a new picture or none; <paramref name="preview"/> false: buttons only (the caller shows the picture).
    /// </summary>
    StackPanel ImageRow(Func<string?> get, Action<string?> set, double height, Action? changed = null, bool preview = true)
    {
        var image = new Image { Height = height, MaxWidth = height * 2, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0), FlowDirection = FlowDirection.LeftToRight };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        var choose = Small("صورة...", null);
        var capture = Small("التقاط", null, "التقاط جزء من الشاشة: زر أو أيقونة من Excel أو Word، كتلة Scratch، جزء من نافذة...");
        var remove = Small("بدون صورة", null);
        void Show()
        {
            image.Source = preview ? QuizImages.Decode(get()) : null;
            image.Visibility = image.Source is null ? Visibility.Collapsed : Visibility.Visible;
            remove.Visibility = get() is null ? Visibility.Collapsed : Visibility.Visible;
        }
        choose.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "صور|*.jpg;*.jpeg;*.png;*.bmp;*.gif" };
            if (dlg.ShowDialog(this) != true) return;
            try { set(QuizImages.Load(dlg.FileName)); }
            catch (Exception ex) { Dialogs.Warn("تعذر فتح الصورة: " + ex.Message); }
            Show();
            changed?.Invoke();
        };
        capture.Click += (_, _) =>
        {
            if (ScreenCapture.Pick(this) is not { } part) return;
            try { set(QuizImages.FromBitmap(part)); }
            catch (Exception ex) { Dialogs.Warn("تعذر حفظ الصورة الملتقطة: " + ex.Message); }
            Show();
            changed?.Invoke();
        };
        remove.Click += (_, _) => { set(null); Show(); changed?.Invoke(); };
        panel.Children.Add(image);
        panel.Children.Add(choose);
        panel.Children.Add(capture);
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

    /// <summary>Questions written by an AI assistant from a lesson, added after the question being edited.</summary>
    void ImportAi()
    {
        var picked = AiImportWindow.Ask(this);
        if (picked is null || picked.Count == 0) return;
        if (_quiz.Questions.Count == 1 && IsBlank(_quiz.Questions[0])) _quiz.Questions.Clear();
        int at = _current is null || !_quiz.Questions.Contains(_current) ? _quiz.Questions.Count : _quiz.Questions.IndexOf(_current) + 1;
        _quiz.Questions.InsertRange(at, picked);
        RefreshList(at);
        int pictures = picked.Count(q => !string.IsNullOrWhiteSpace(q.ImageHint));
        UpdateInfo($" — أُضيف {picked.Count} سؤال (غير محفوظ)");
        if (pictures > 0) Dialogs.Info($"أُضيف {picked.Count} سؤال. {pictures} منها تقترح صورة (علامة [صورة؟] في القائمة): أضفها أو اضغط «تجاهل».");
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
        // Agents older than 1.3.39 show order / gaps questions as plain choices.
        if (_quiz.Questions.Any(q => q.Kind != QuizKind.Choice))
        {
            var old = _targetPcs.Where(p => p.Online && (!Version.TryParse(p.Version ?? "", out var v) || v < QuizQuestion.KindsSince))
                .Select(p => p.PcLabel).ToList();
            if (old.Count > 0 && !Dialogs.Confirm(
                    $"أسئلة الترتيب وملء الفراغات تحتاج برنامج التلميذ {QuizQuestion.KindsSince} أو أحدث. " +
                    $"هذه الحواسيب لها إصدار أقدم ولن تعرض هذه الأسئلة كما يجب:\n\n{string.Join("، ", old.Take(15))}{(old.Count > 15 ? "..." : "")}\n\n" +
                    "حدّث برنامج التلميذ فيها أولاً. هل تريد الإرسال رغم ذلك؟"))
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
