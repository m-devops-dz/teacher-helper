using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows.Media.Imaging;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

// ---------------------------------------------------------------- the quiz as the teacher writes it

public sealed class QuizChoice
{
    public string Id { get; set; } = Crypto.NewNonce().Substring(0, 8);
    public string Text { get; set; } = "";

    /// <summary>JPEG, base64 (already shrunk, see <see cref="QuizImages"/>).</summary>
    public string? Image { get; set; }
    public bool Correct { get; set; }

    /// <summary>Gaps question: the gap this card fills (1..); 0 = an extra card, to make it harder.</summary>
    public int Gap { get; set; }

    /// <summary>Two cards with the same word or picture are interchangeable when grading.</summary>
    internal string Content => (Text ?? "").Trim() + "|" + (Image ?? "");
}

/// <summary>Multiple choice; put items in order; drag words / pictures into gaps.</summary>
public enum QuizKind { Choice, Order, Gaps }

/// <summary>A gap on the question's picture, in fractions of the picture's width and height.</summary>
public sealed class QuizGap
{
    public int Number { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
}

public sealed class QuizQuestion
{
    /// <summary>Quick choices in the editor; any other value in quarter points can be typed (4.5, 0.75, 6).</summary>
    public static readonly double[] PointChoices = { 0.5, 1, 1.5, 2 };
    public const double MaxPoints = 100;

    /// <summary>More than 0, at most <see cref="MaxPoints"/>, in quarter points.</summary>
    public static bool ValidPoints(double p) => p > 0 && p <= MaxPoints && Math.Abs(p * 4 - Math.Round(p * 4)) < 1e-9;

    /// <summary>"4.5", "4,5", "4.5 ن": null when it is not a valid number of points.</summary>
    public static double? ParsePoints(string? text)
    {
        var t = new string((text ?? "").Trim().Replace('،', '.').Replace(',', '.').TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return null;
        return ValidPoints(p) ? p : null;
    }
    public const int MaxGaps = 4, MaxCards = 8, MaxItems = 8;

    /// <summary>First student program that knows the order and gaps questions.</summary>
    public static readonly Version KindsSince = new(1, 3, 39);

    public string Id { get; set; } = Crypto.NewNonce().Substring(0, 8);
    public string Text { get; set; } = "";
    public string? Image { get; set; }
    public List<QuizChoice> Answers { get; set; } = new();

    /// <summary>Several correct answers: the student ticks boxes instead of choosing one.</summary>
    public bool Multiple { get; set; }

    /// <summary>What the question is worth (<see cref="ValidPoints"/>).</summary>
    public double Points { get; set; } = 1;

    /// <summary>
    /// Order: <see cref="Answers"/> are the items in the right order. Gaps: <see cref="Answers"/> are the cards, each
    /// with the gap it fills (<see cref="QuizChoice.Gap"/>).
    /// </summary>
    public QuizKind Kind { get; set; }

    /// <summary>Gaps: boxes drawn on <see cref="Image"/> (<see cref="Gaps"/>); otherwise "[1]", "[2]"... in <see cref="Text"/>.</summary>
    public bool GapsOnImage { get; set; }
    public List<QuizGap> Gaps { get; set; } = new();

    /// <summary>Gaps on the picture: the buttons stay visible, the student names them (not where they are, but what they do).</summary>
    public bool GapsKeepPicture { get; set; }

    /// <summary>Picture suggested by the AI assistant (a description; the teacher adds the picture). Not sent to the students.</summary>
    public string? ImageHint { get; set; }

    /// <summary>The gaps of a gaps question, in reading order.</summary>
    public List<int> GapNumbers() => GapsOnImage ? Gaps.Select(g => g.Number).ToList() : QuizKinds.TextGaps(Text);

    /// <summary>The answers the students see: those with a text or a picture.</summary>
    public List<QuizChoice> Filled() => Answers.Where(a => !string.IsNullOrWhiteSpace(a.Text) || a.Image is not null).ToList();

    /// <summary>A copy with new ids, so that a question imported twice (or exported and imported back) stays distinct.</summary>
    public QuizQuestion Clone() => new()
    {
        Text = Text,
        Image = Image,
        Multiple = Multiple,
        Points = Points,
        Kind = Kind,
        GapsOnImage = GapsOnImage,
        GapsKeepPicture = GapsKeepPicture,
        ImageHint = ImageHint,
        Gaps = Gaps.Select(g => new QuizGap { Number = g.Number, X = g.X, Y = g.Y, W = g.W, H = g.H }).ToList(),
        Answers = Answers.Select(a => new QuizChoice { Text = a.Text, Image = a.Image, Correct = a.Correct, Gap = a.Gap }).ToList(),
    };
}

public sealed class Quiz
{
    public string Title { get; set; } = L.T("اختبار");
    public bool ShuffleAnswers { get; set; } = true;

    /// <summary>The questions in a different order on each PC (quiz files without this setting: random, as before).</summary>
    public bool ShuffleQuestions { get; set; } = true;

    /// <summary>Show the score to the student right after they finish.</summary>
    public bool ShowScore { get; set; } = true;

    /// <summary>Fill the name box with the registered student(s) of the PC, to confirm. Off by default (also for quiz files without this setting).</summary>
    public bool PrefillName { get; set; }

    /// <summary>Time allowed, in minutes; 0 = no limit. The teacher can add time during the quiz.</summary>
    public int DurationMinutes { get; set; }

    /// <summary>Several correct answers, only some of them ticked (and no wrong one): half the points, else 0.</summary>
    public bool HalfIfMissing { get; set; }

    /// <summary>Several correct answers, all of them ticked plus a wrong one: half the points, else 0.</summary>
    public bool HalfIfWrong { get; set; }

    /// <summary>Order and gaps questions: full points or 0 (else a share of the points for each right part).</summary>
    public bool AllOrNothing { get; set; }
    public List<QuizQuestion> Questions { get; set; } = new();

    public double MaxPoints => Questions.Sum(q => q.Points);

    /// <summary>Returns what is missing before the quiz can be sent, or null.</summary>
    public string? Problem()
    {
        if (Questions.Count == 0) return L.T("أضف سؤالاً واحداً على الأقل.");
        if (DurationMinutes < 0 || DurationMinutes > QuizSession.MaxMinutes) return L.T("مدة الاختبار: من 0 (بدون حد) إلى {0} دقيقة.", QuizSession.MaxMinutes);
        for (int i = 0; i < Questions.Count; i++)
        {
            var q = Questions[i];
            var n = L.T("السؤال {0}: ", i + 1);
            if (string.IsNullOrWhiteSpace(q.Text) && q.Image is null) return n + L.T("اكتب نص السؤال أو أضف صورة.");
            if (!QuizQuestion.ValidPoints(q.Points)) return n + L.T("نقاط السؤال: عدد أكبر من 0 بأرباع النقطة (مثال: 0.5 أو 2 أو 4.5).");
            if (q.Kind != QuizKind.Choice)
            {
                if (KindProblem(q) is { } p) return n + p;
                continue;
            }
            var filled = q.Filled();
            if (filled.Count < 2) return n + L.T("يلزم جوابان على الأقل.");
            if (q.Multiple && filled.Count(a => a.Correct) == 0) return n + L.T("حدد إجابة صحيحة واحدة على الأقل.");
            if (!q.Multiple && filled.Count(a => a.Correct) != 1) return n + L.T("حدد جواباً صحيحاً واحداً.");
        }
        return null;
    }

    static string? KindProblem(QuizQuestion q)
    {
        var filled = q.Filled();
        if (q.Kind == QuizKind.Order)
        {
            if (filled.Count < 2) return L.T("يلزم عنصران على الأقل للترتيب.");
            if (filled.Count > QuizQuestion.MaxItems) return L.T("{0} عناصر على الأكثر.", QuizQuestion.MaxItems);
            if (filled.Select(a => a.Content).Distinct().Count() < filled.Count) return L.T("عنصران متطابقان: لا يمكن معرفة ترتيبهما.");
            return null;
        }
        var gaps = q.GapNumbers();
        if (q.GapsOnImage && q.Image is null) return L.T("اختر صورة ثم ارسم عليها الفراغات.");
        if (gaps.Count == 0)
            return q.GapsOnImage ? L.T("ارسم فراغاً واحداً على الأقل على الصورة.") : L.T("ضع فراغاً واحداً على الأقل في النص: [1] أو [2]...");
        if (gaps.Count > QuizQuestion.MaxGaps) return L.T("{0} فراغات على الأكثر.", QuizQuestion.MaxGaps);
        if (filled.Count > QuizQuestion.MaxCards) return L.T("{0} بطاقات على الأكثر.", QuizQuestion.MaxCards);
        foreach (var g in gaps)
        {
            int cards = filled.Count(a => a.Gap == g);
            if (cards == 0) return L.T("الفراغ {0} بدون بطاقة: اكتب كلمته أو أضف صورته في البطاقات.", g);
            if (cards > 1) return L.T("للفراغ {0} أكثر من بطاقة: بطاقة واحدة لكل فراغ.", g);
        }
        if (filled.FirstOrDefault(a => a.Gap != 0 && !gaps.Contains(a.Gap)) is { } lost)
            return L.T("بطاقة مرتبطة بالفراغ {0} وهو غير موجود.", lost.Gap);
        return null;
    }

    /// <summary>
    /// Points earned for the answers ticked. One correct answer: all or nothing. Several: all the correct ones and
    /// nothing else = full points; only some of the correct ones, or all of them plus a wrong one = half or 0, as the
    /// teacher chose; both mistakes at once, or every answer ticked = 0.
    /// </summary>
    public double Grade(QuizQuestion q, ICollection<string>? ticked, out QuizMark mark)
    {
        if (q.Kind != QuizKind.Choice) return GradeParts(q, ticked?.ToList() ?? new List<string>(), out mark);
        var filled = q.Filled();
        var chosen = filled.Where(a => ticked is not null && ticked.Contains(a.Id)).ToList();
        if (chosen.Count == 0)
        {
            mark = QuizMark.None;
            return 0;
        }
        int right = chosen.Count(a => a.Correct), wrong = chosen.Count - right;
        bool missing = right < filled.Count(a => a.Correct);
        double factor =
            right == 0 ? 0
            : !missing && wrong == 0 ? 1
            : !q.Multiple || (missing && wrong > 0) || chosen.Count == filled.Count ? 0
            : missing ? (HalfIfMissing ? 0.5 : 0)
            : HalfIfWrong ? 0.5 : 0;
        mark = factor == 1 ? QuizMark.Correct : factor > 0 ? QuizMark.Partial : QuizMark.Wrong;
        return q.Points * factor;
    }

    /// <summary>
    /// Order: one part per link (start → first item, each item → the next, last item → end): n items = n + 1 links.
    /// One mistake (two neighbours swapped, or one item moved) breaks about half of 5 items' links, wherever it is;
    /// the list reversed = 0. Gaps: one part per gap holding the right card. The points earned are the share of right
    /// parts, rounded down to a quarter point (or all or nothing, <see cref="AllOrNothing"/>).
    /// </summary>
    double GradeParts(QuizQuestion q, List<string> given, out QuizMark mark)
    {
        if (given.Count == 0)
        {
            mark = QuizMark.None;
            return 0;
        }
        int right = Parts(q, given).Count(p => p);
        int total = Math.Max(1, q.Kind == QuizKind.Order ? q.Filled().Count + 1 : q.GapNumbers().Count);
        double points = right >= total ? q.Points : AllOrNothing ? 0 : Math.Floor(q.Points * right / total * 4) / 4;
        mark = points >= q.Points ? QuizMark.Correct : points > 0 ? QuizMark.Partial : QuizMark.Wrong;
        return points;
    }

    /// <summary>
    /// Order: the links of the student's order, whether each one is right: [0] start → first item, [i] item i-1 →
    /// item i, [last] last item → end (items + 1 links). Gaps: for each gap filled, in <paramref name="given"/>'s
    /// order, whether its card is the right one.
    /// </summary>
    public static List<bool> Parts(QuizQuestion q, List<string> given)
    {
        var filled = q.Filled();
        var result = new List<bool>();
        if (q.Kind == QuizKind.Order)
        {
            var index = given.Select(id => filled.FindIndex(a => a.Id == id)).Where(i => i >= 0).ToList();
            if (index.Count == 0) return result;
            result.Add(index[0] == 0);
            for (int i = 0; i + 1 < index.Count; i++) result.Add(index[i + 1] == index[i] + 1);
            result.Add(index[index.Count - 1] == filled.Count - 1);
            return result;
        }
        foreach (var entry in given)
        {
            if (!QuizKinds.TryParseGap(entry, out int gap, out var id)) continue;
            result.Add(IsRightCard(q, gap, id));
        }
        return result;
    }

    /// <summary>The card belongs in that gap (or is the same word / picture as the one that does).</summary>
    public static bool IsRightCard(QuizQuestion q, int gap, string cardId)
    {
        var filled = q.Filled();
        var placed = filled.FirstOrDefault(a => a.Id == cardId);
        var right = filled.FirstOrDefault(a => a.Gap == gap);
        return placed is not null && right is not null && placed.Content == right.Content;
    }

    /// <summary>What the students receive: empty answers dropped, and no "correct" flags.</summary>
    public QuizStartPayload ToPayload(string quizId) => new()
    {
        QuizId = quizId,
        Title = Title,
        ShuffleAnswers = ShuffleAnswers,
        ShuffleQuestions = ShuffleQuestions,
        Questions = Questions.Select(q => new QuizQuestionPayload
        {
            Id = q.Id,
            Text = q.Text,
            Image = q.Image,
            Multiple = q.Multiple && q.Kind == QuizKind.Choice,
            Points = q.Points,
            Kind = q.Kind switch { QuizKind.Order => QuizKinds.Order, QuizKind.Gaps => QuizKinds.Gaps, _ => "" },
            GapsOnImage = q.Kind == QuizKind.Gaps && q.GapsOnImage,
            GapsKeepPicture = q.Kind == QuizKind.Gaps && q.GapsOnImage && q.GapsKeepPicture,
            Gaps = q.Kind == QuizKind.Gaps && q.GapsOnImage
                ? q.Gaps.Select(g => new QuizGapPayload { Number = g.Number, X = g.X, Y = g.Y, W = g.W, H = g.H }).ToList()
                : new List<QuizGapPayload>(),
            Answers = Shuffled(q).Select(a => new QuizAnswerChoice { Id = a.Id, Text = a.Text, Image = a.Image }).ToList(),
        }).ToList(),
    };

    static readonly Random Random = new();

    /// <summary>
    /// The items of an order question never arrive in the right order (the student must move something), and the
    /// cards of a gaps question are mixed, a new way for each PC. Multiple choice: shuffled by the PC itself.
    /// </summary>
    static List<QuizChoice> Shuffled(QuizQuestion q)
    {
        var filled = q.Filled();
        if (q.Kind == QuizKind.Choice || filled.Count < 2) return filled;
        for (int attempt = 0; ; attempt++)
        {
            var mixed = filled.OrderBy(_ => Random.Next()).ToList();
            if (q.Kind == QuizKind.Gaps || attempt > 20 || !mixed.SequenceEqual(filled)) return mixed;
        }
    }
}

/// <summary>What the teacher enters each time a quiz is sent (not stored in the quiz file).</summary>
public sealed class QuizSetup
{
    /// <summary>Saved and compared in Arabic (settings, reports, the marks file); shown with <see cref="KindLabel"/>.</summary>
    public static readonly string[] Kinds = { "فرض", "امتحان", "نشاط" }; // no-l10n

    /// <summary>A kind in the program's language.</summary>
    public static string KindLabel(string kind) =>
        kind == Kinds[0] ? L.T("فرض") : kind == Kinds[1] ? L.T("امتحان") : kind == Kinds[2] ? L.T("نشاط") : kind;
    public static readonly int[] FontChoices = { 60, 70, 80, 90, 100, 115, 130, 150 };

    public string Kind { get; set; } = Kinds[0];
    public string ClassName { get; set; } = "";
    public string Group { get; set; } = "";
    public int FontPercent { get; set; } = 100;

    /// <summary>The students type their names and wait; the teacher starts the questions and the clock for everyone.</summary>
    public bool WaitForStart { get; set; } = true;

    /// <summary>The students pick their names from the class list of the school's marks file (<see cref="GradeBook"/>).</summary>
    public bool UseRoster { get; set; }
    public string RosterFile { get; set; } = "";

    /// <summary>Name of the sheet (tab) of the class group in <see cref="RosterFile"/>.</summary>
    public string RosterSheet { get; set; } = "";

    /// <summary>Choose from the whole list; otherwise type the first letters and pick among the names that match.</summary>
    public bool RosterPickOnly { get; set; }

    /// <summary>A name that is not in the list is accepted too.</summary>
    public bool RosterOthers { get; set; }

    /// <summary>The names sent to the students (read from the file when the quiz starts; not saved in the settings).</summary>
    [System.Web.Script.Serialization.ScriptIgnore]
    public List<string> Roster { get; set; } = new();

    /// <summary>"فرض — 3 م 2 — الفوج 1"</summary>
    public string Describe() =>
        string.Join(" — ", new[] { KindLabel(Kind), ClassName, Group.Length == 0 ? "" : L.T("الفوج ") + Group }.Where(x => x.Length > 0));
}

/// <summary>
/// Quizzes are JSON files (pictures included) in %ProgramData%\TeacherHelper\quizzes: the teacher installer puts the
/// ready-made quizzes there and lets every account of the PC change them.
/// </summary>
static class QuizStore
{
    public static string Folder => Path.Combine(AppPaths.MachineDir, "quizzes");

    /// <summary>Up to version 1.2.7 each Windows account had its own folder.</summary>
    static string OldFolder => Path.Combine(AppPaths.RoamingDir, "quizzes");

    /// <summary>Creates the folder and copies in the quizzes of the old per-account folder (once: those already there are kept).</summary>
    public static void Prepare()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            if (!Directory.Exists(OldFolder)) return;
            foreach (var old in Directory.GetFiles(OldFolder, "*.quiz"))
            {
                var target = Path.Combine(Folder, Path.GetFileName(old));
                if (!File.Exists(target)) File.Copy(old, target);
            }
            Directory.Move(OldFolder, OldFolder + ".old");
        }
        catch (Exception ex)
        {
            Log.Error("Preparing the quiz folder failed", ex);
        }
    }

    public static IEnumerable<string> List() =>
        Directory.Exists(Folder)
            ? Directory.GetFiles(Folder, "*.quiz").OrderByDescending(File.GetLastWriteTime)
            : Enumerable.Empty<string>();

    public static Quiz Load(string path) => Json.Deserialize<Quiz>(File.ReadAllText(path, Encoding.UTF8));

    public static string Save(Quiz quiz, string? path)
    {
        path ??= Path.Combine(Folder, SafeName(quiz.Title, "quiz") + ".quiz");
        JsonFile.Save(path, quiz);
        return path;
    }

    /// <summary>Some questions of a quiz as a quiz file of their own (with the same settings), to import elsewhere.</summary>
    public static void Export(Quiz from, IEnumerable<QuizQuestion> questions, string path)
    {
        var quiz = new Quiz
        {
            Title = Path.GetFileNameWithoutExtension(path),
            ShuffleAnswers = from.ShuffleAnswers,
            ShuffleQuestions = from.ShuffleQuestions,
            ShowScore = from.ShowScore,
            PrefillName = from.PrefillName,
            DurationMinutes = from.DurationMinutes,
            HalfIfMissing = from.HalfIfMissing,
            HalfIfWrong = from.HalfIfWrong,
            AllOrNothing = from.AllOrNothing,
            Questions = questions.Select(q => q.Clone()).ToList(),
        };
        JsonFile.Save(path, quiz);
    }

    /// <summary>Characters Windows refuses in file names replaced by "_".</summary>
    public static string SafeName(string text, string fallback)
    {
        var name = new string(text.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
        return name.Length == 0 ? fallback : name;
    }
}

static class QuizImages
{
    /// <summary>Shrinks a picture to ≤ 800 px and re-encodes it as JPEG, so a 20-question quiz stays small on the Wi-Fi.</summary>
    public static string Load(string path)
    {
        var probe = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.UriSource = new Uri(path);
        if (probe.PixelWidth >= probe.PixelHeight && probe.PixelWidth > 800) img.DecodePixelWidth = 800;
        else if (probe.PixelHeight > probe.PixelWidth && probe.PixelHeight > 800) img.DecodePixelHeight = 800;
        img.EndInit();
        var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
        encoder.Frames.Add(BitmapFrame.Create(img));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>
    /// A screen capture or a part of a picture: PNG keeps buttons and icons sharp; ≤ 800 px, and JPEG when the PNG
    /// would be heavy (a photo).
    /// </summary>
    public static string FromBitmap(BitmapSource source)
    {
        double scale = Math.Min(1, 800.0 / Math.Max(source.PixelWidth, source.PixelHeight));
        if (scale < 1) source = new TransformedBitmap(source, new System.Windows.Media.ScaleTransform(scale, scale));
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        png.Save(ms);
        if (ms.Length <= 250_000) return Convert.ToBase64String(ms.ToArray());
        var jpeg = new JpegBitmapEncoder { QualityLevel = 85 };
        jpeg.Frames.Add(BitmapFrame.Create(source));
        using var small = new MemoryStream();
        jpeg.Save(small);
        return Convert.ToBase64String(small.ToArray());
    }

    /// <summary>A part of a picture, given in fractions of its size (a gap drawn on it becomes the card to drag).</summary>
    public static string? Crop(string? base64, double x, double y, double w, double h)
    {
        if (Decode(base64) is not { } img) return null;
        int px = (int)Math.Round(x * img.PixelWidth), py = (int)Math.Round(y * img.PixelHeight);
        int pw = (int)Math.Round(w * img.PixelWidth), ph = (int)Math.Round(h * img.PixelHeight);
        px = Math.Max(0, Math.Min(px, img.PixelWidth - 1));
        py = Math.Max(0, Math.Min(py, img.PixelHeight - 1));
        pw = Math.Max(1, Math.Min(pw, img.PixelWidth - px));
        ph = Math.Max(1, Math.Min(ph, img.PixelHeight - py));
        try
        {
            return FromBitmap(new CroppedBitmap(img, new System.Windows.Int32Rect(px, py, pw, ph)));
        }
        catch (Exception ex)
        {
            Log.Error("Cutting a part of a quiz picture failed", ex);
            return null;
        }
    }

    public static BitmapImage? Decode(string? base64)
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
            return img;
        }
        catch
        {
            return null;
        }
    }
}

// ---------------------------------------------------------------- a quiz in progress

/// <summary>Partial: a question with several correct answers, half the points.</summary>
public enum QuizMark { None, Correct, Wrong, Partial }

public sealed class QuizCell : ObservableObject
{
    QuizMark _mark;
    double _points;
    bool _current;
    public QuizMark Mark { get => _mark; set => Set(ref _mark, value); }

    /// <summary>Points earned for this question.</summary>
    public double Points { get => _points; set => Set(ref _points, value); }

    /// <summary>The student is on this question right now.</summary>
    public bool IsCurrent { get => _current; set => Set(ref _current, value); }

    public QuizRow Row { get; set; } = null!;
    public QuizQuestion Question { get; set; } = null!;
    public int Number { get; set; }
}

/// <summary>One student PC in the live results.</summary>
public sealed class QuizRow : ObservableObject
{
    string? _name;
    bool _submitted, _timedOut;
    double _score;

    public QuizRow(StudentItem pc, Quiz quiz)
    {
        Pc = pc;
        OutOf = quiz.MaxPoints;
        for (int i = 0; i < quiz.Questions.Count; i++)
            Cells.Add(new QuizCell { Row = this, Question = quiz.Questions[i], Number = i + 1 });
    }

    public StudentItem Pc { get; }
    public ObservableCollection<QuizCell> Cells { get; } = new();
    public double OutOf { get; }

    /// <summary>Question id → the answer ids ticked by the student (questions without any are left out).</summary>
    public Dictionary<string, List<string>> Answers { get; } = new();

    public string? Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(Status)); } }
    public bool Submitted
    {
        get => _submitted;
        set
        {
            if (!Set(ref _submitted, value)) return;
            if (value) SetCurrent("");
            Raise(nameof(Status));
        }
    }

    /// <summary>Marks the question the student is looking at ("" = none).</summary>
    internal void SetCurrent(string questionId)
    {
        foreach (var c in Cells) c.IsCurrent = questionId.Length > 0 && c.Question.Id == questionId;
    }
    public double Score { get => _score; set { if (Set(ref _score, value)) Raise(nameof(ScoreText)); } }

    /// <summary>Submitted by the PC because the time ran out.</summary>
    public bool TimedOut { get => _timedOut; set { if (Set(ref _timedOut, value)) Raise(nameof(Status)); } }

    /// <summary>When the answers were handed in (local time).</summary>
    public DateTime? SubmittedAt { get; set; }

    /// <summary>Last "start over" (the PC may still report the old name for a moment).</summary>
    internal DateTime ResetAt { get; set; }

    public string ScoreText => QuizText.Fraction(Score, OutOf);

    /// <summary>Another PC of the quiz has the same student name (<see cref="QuizSession.MarkDuplicates"/>).</summary>
    public bool Duplicate { get => _duplicate; internal set { if (Set(ref _duplicate, value)) Raise(nameof(Status)); } }
    bool _duplicate;

    public string Status => (Duplicate ? L.T("اسم مكرر! — ") : "") + PlainStatus;

    string PlainStatus =>
        Submitted ? (TimedOut ? L.T("انتهى وقته") : L.T("أنهى"))
        : !Pc.Online ? L.T("غير متصل")
        : Name is null ? L.T("يكتب اسمه...")
        : Waiting ? L.T("جاهز، ينتظر البدء")
        : L.T("يجيب ({0}/{1})", Answers.Count, Cells.Count);

    /// <summary>The quiz has not been started by the teacher yet (see <see cref="QuizSetup.WaitForStart"/>).</summary>
    internal bool Waiting
    {
        get => _waiting;
        set { if (_waiting != value) { _waiting = value; Raise(nameof(Status)); } }
    }
    bool _waiting;

    /// <summary>Only a PC that is not connected can be taken out of the quiz.</summary>
    public bool CanRemove => !Pc.Online;

    internal void Refresh()
    {
        Raise(nameof(Status));
        Raise(nameof(CanRemove));
    }

    readonly Dictionary<string, long> _answerSeq = new();

    /// <summary>
    /// False for an answer older than one already applied (a copy sent again after a Wi-Fi drop that arrives late).
    /// 0 = agent older than 1.3.18: always applied, as before.
    /// </summary>
    internal bool IsNewest(string questionId, long seq)
    {
        if (seq <= 0) return true;
        if (_answerSeq.TryGetValue(questionId, out var last) && seq < last) return false;
        _answerSeq[questionId] = seq;
        return true;
    }
}

public sealed class QuizSession
{
    public const int MaxMinutes = 600;

    public QuizSession(Quiz quiz, QuizSetup setup)
        : this(quiz, setup, Crypto.NewNonce(), DateTime.Now, setup.WaitForStart,
            !setup.WaitForStart && quiz.DurationMinutes > 0 ? DateTime.UtcNow.AddMinutes(quiz.DurationMinutes) : null)
    {
    }

    internal QuizSession(Quiz quiz, QuizSetup setup, string id, DateTime startedAt, bool waiting, DateTime? endsAt)
    {
        Quiz = quiz;
        Setup = setup;
        Id = id;
        StartedAt = startedAt;
        Waiting = waiting;
        BeganAt = waiting ? null : startedAt;
        EndsAt = endsAt;
        Report = new QuizReport(this);
    }

    /// <summary>When the questions showed (null: still waiting for the names).</summary>
    public DateTime? BeganAt { get; private set; }

    /// <summary>A quiz ended this soon after its questions showed was started by mistake (wrong quiz, kind or class).</summary>
    public static readonly TimeSpan MistakeTime = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Ended before the questions were up <see cref="MistakeTime"/> (or never started): its report is not kept when
    /// nobody handed in, so a student never gets an empty one besides the real one.
    /// </summary>
    public bool EndedEarly => BeganAt is not { } began || DateTime.Now - began < MistakeTime;

    public bool AnyHandedIn => Rows.Any(r => r.Submitted);

    /// <summary>Names being typed; the questions and the clock wait for <see cref="Begin"/>.</summary>
    public bool Waiting { get; private set; }

    /// <summary>The teacher starts the quiz: the clock runs from now.</summary>
    public void Begin()
    {
        if (!Waiting) return;
        Waiting = false;
        BeganAt = DateTime.Now;
        if (Quiz.DurationMinutes > 0) EndsAt = DateTime.UtcNow.AddMinutes(Quiz.DurationMinutes);
        foreach (var r in Rows) r.Waiting = false;
    }

    public Quiz Quiz { get; }

    /// <summary>When the teacher ended it (late answers are still taken for a while).</summary>
    public DateTime EndedAt { get; set; }

    /// <summary>Kind, class and group; the text size can change during the quiz.</summary>
    public QuizSetup Setup { get; }
    public string Id { get; }
    public DateTime StartedAt { get; }

    /// <summary>Saved by itself in the teacher's documents.</summary>
    public QuizReport Report { get; }

    /// <summary>End of the quiz on the teacher's clock (UTC); null = no time limit.</summary>
    public DateTime? EndsAt { get; private set; }

    /// <summary>Whole seconds left, rounded up; null = no time limit.</summary>
    public int? SecondsLeft => EndsAt is { } end ? (int)Math.Max(0, Math.Ceiling((end - DateTime.UtcNow).TotalSeconds)) : null;

    /// <summary>
    /// More time for everyone. Without a limit yet, this sets one; after the end, the new time counts from now.
    /// </summary>
    public void AddTime(int minutes)
    {
        var now = DateTime.UtcNow;
        var from = EndsAt is { } end && end > now ? end : now;
        var next = from.AddMinutes(minutes);
        if (next > now.AddMinutes(MaxMinutes)) next = now.AddMinutes(MaxMinutes);
        EndsAt = next;
    }
    public ObservableCollection<QuizRow> Rows { get; } = new();

    public QuizRow? RowFor(StudentItem pc) => Rows.FirstOrDefault(r => r.Pc == pc);

    public QuizRow AddRow(StudentItem pc)
    {
        var row = RowFor(pc);
        if (row is not null) return row;
        row = new QuizRow(pc, Quiz) { Waiting = Waiting };
        Rows.Add(row);
        return row;
    }

    /// <summary>A PC that is not there (off, or not in this lesson): out of the results and the report.</summary>
    public void RemoveRow(QuizRow row)
    {
        if (!Rows.Remove(row)) return;
        Report.Removed(row);
        MarkDuplicates();
    }

    /// <summary>The quiz for one PC, with what that student already answered (resent after a reboot).</summary>
    public QuizStartPayload PayloadFor(QuizRow row, bool reset = false)
    {
        var p = Quiz.ToPayload(Id);
        p.Waiting = Waiting;
        p.Duration = Waiting && Quiz.DurationMinutes > 0 ? Quiz.DurationMinutes * 60 : null;
        p.Reset = reset;
        p.Kind = QuizSetup.KindLabel(Setup.Kind); // shown to the students only
        p.ClassName = Setup.ClassName;
        p.Group = Setup.Group;
        p.Acks = true;
        p.FontPercent = Setup.FontPercent;
        if (Setup.Roster.Count > 0)
        {
            p.Roster = Setup.Roster;
            p.RosterPickOnly = Setup.RosterPickOnly;
            p.RosterOthers = Setup.RosterOthers;
        }
        p.Name = row.Name ?? (Quiz.PrefillName ? row.Pc.StudentNames : null);
        p.SecondsLeft = SecondsLeft;
        foreach (var a in row.Answers)
        {
            p.Selections[a.Key] = new List<string>(a.Value);
            p.Answers[a.Key] = a.Value[0];
        }
        return p;
    }

    /// <summary>The student ticked / unticked: <paramref name="answerIds"/> is everything ticked now for that question.</summary>
    public void Answer(QuizRow row, string questionId, IEnumerable<string> answerIds)
    {
        int index = Quiz.Questions.FindIndex(q => q.Id == questionId);
        if (index < 0) return;
        var question = Quiz.Questions[index];
        var ids = question.Kind == QuizKind.Gaps ? GapAnswers(question, answerIds)
            : answerIds.Where(id => question.Answers.Any(a => a.Id == id)).Distinct().ToList();
        if (question.Kind == QuizKind.Choice && !question.Multiple && ids.Count > 1) ids = ids.Take(1).ToList();
        if (ids.Count == 0) row.Answers.Remove(questionId);
        else row.Answers[questionId] = ids;
        var cell = row.Cells[index];
        cell.Points = Quiz.Grade(question, ids, out var mark);
        cell.Mark = mark;
        row.Score = row.Cells.Sum(c => c.Points);
        row.Refresh();
    }

    /// <summary>"gap=card" entries of real gaps and cards, each gap and each card once, in gap order.</summary>
    static List<string> GapAnswers(QuizQuestion q, IEnumerable<string> entries)
    {
        var gaps = q.GapNumbers();
        var map = new SortedDictionary<int, string>();
        foreach (var e in entries)
        {
            if (!QuizKinds.TryParseGap(e, out int gap, out var id) || !gaps.Contains(gap) || map.ContainsKey(gap) || map.ContainsValue(id)) continue;
            if (q.Answers.Any(a => a.Id == id)) map[gap] = id;
        }
        return map.Select(kv => QuizKinds.GapAnswer(kv.Key, kv.Value)).ToList();
    }

    /// <summary>Flags the rows whose student name is also on another PC.</summary>
    public void MarkDuplicates()
    {
        var counts = Rows.Where(r => !string.IsNullOrWhiteSpace(r.Name)).GroupBy(r => QuizNames.Normalize(r.Name))
            .ToDictionary(g => g.Key, g => g.Count());
        foreach (var r in Rows)
            r.Duplicate = !string.IsNullOrWhiteSpace(r.Name) && counts.TryGetValue(QuizNames.Normalize(r.Name), out int n) && n > 1;
    }

    /// <summary>
    /// The PC <paramref name="to"/> just got a name that another, unfinished row has: the student left a PC that stopped
    /// working for an empty one. Null when it is not that case (a plain duplicate, or <paramref name="to"/> already answered).
    /// </summary>
    public QuizRow? MovedFrom(QuizRow to)
    {
        if (string.IsNullOrWhiteSpace(to.Name) || to.Submitted || to.Answers.Count > 0) return null;
        return Rows.FirstOrDefault(r => r != to && !r.Submitted && r.Name is not null && QuizNames.Same(r.Name, to.Name!));
    }

    /// <summary>The answers of <paramref name="from"/> go to <paramref name="to"/>, and <paramref name="from"/> leaves the quiz.</summary>
    public void Move(QuizRow from, QuizRow to)
    {
        foreach (var a in from.Answers.ToList()) Answer(to, a.Key, a.Value);
        RemoveRow(from);
    }

    public void Reset(QuizRow row)
    {
        row.Answers.Clear();
        foreach (var c in row.Cells)
        {
            c.Mark = QuizMark.None;
            c.Points = 0;
        }
        row.Score = 0;
        row.SetCurrent("");
        row.Name = null;
        MarkDuplicates();
        row.ResetAt = DateTime.Now;
        row.Submitted = false;
        row.TimedOut = false;
        row.SubmittedAt = null;
    }

    /// <summary>
    /// Results as a tab-separated UTF-16 file with the .csv extension: Excel opens it correctly in every
    /// language version (the ";" vs "," separator and Arabic text problems of plain CSV do not occur).
    /// One column per question with the points earned (empty: not answered).
    /// </summary>
    public void Export(string path)
    {
        var sb = new StringBuilder();
        sb.Append(Clean(Quiz.Title)).Append('\t').Append(Clean(Setup.Describe())).Append('\t')
            .Append(StartedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append(L.T("الحاسوب\tالاسم"));
        for (int i = 0; i < Quiz.Questions.Count; i++)
            sb.Append(L.T("\tس")).Append(i + 1).Append(" (").Append(QuizText.Number(Quiz.Questions[i].Points)).Append(')');
        sb.Append(L.T("\tالنتيجة\tمن\tعلى 20\r\n"));
        foreach (var r in Rows)
        {
            sb.Append(Clean(r.Pc.PcLabel)).Append('\t').Append(Clean(r.Name ?? ""));
            foreach (var c in r.Cells) sb.Append('\t').Append(c.Mark == QuizMark.None ? "" : QuizText.Number(c.Points));
            sb.Append('\t').Append(QuizText.Number(r.Score)).Append('\t').Append(QuizText.Number(r.OutOf))
                .Append('\t').Append(QuizText.Number(QuizText.OutOf20(r.Score, r.OutOf))).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), Encoding.Unicode);
    }

    static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}

static class QuizText
{
    /// <summary>"1", "1.5", "0.25" in the PC's own number format (Excel reads the CSV with it too).</summary>
    public static string Number(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.CurrentCulture);

    /// <summary>
    /// "2.5 / 3" kept in that order inside Arabic text, where the right-to-left reordering would show "3 / 2.5".
    /// Left-to-right marks: WPF ignores the embedding characters (U+202A). In sentences "2.5 من 3" reads better.
    /// </summary>
    public static string Fraction(double value, double outOf) => "\u200E" + Number(value) + " / " + Number(outOf) + "\u200E";

    /// <summary>" — ترتيب", " — عدة إجابات صحيحة"... ("" for a plain multiple choice).</summary>
    public static string KindNote(QuizQuestion q) => q.Kind switch
    {
        QuizKind.Order => L.T(" — ترتيب"),
        QuizKind.Gaps => L.T(" — ملء الفراغات"),
        _ => q.Multiple ? L.T(" — عدة إجابات صحيحة") : "",
    };

    /// <summary>The mark on the usual /20 scale.</summary>
    public static double OutOf20(double score, double outOf) => outOf > 0 ? Math.Round(score * 20 / outOf, 2) : 0;
}
