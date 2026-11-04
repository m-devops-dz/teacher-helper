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
}

public sealed class QuizQuestion
{
    public static readonly double[] PointChoices = { 0.5, 1, 1.5, 2 };

    public string Id { get; set; } = Crypto.NewNonce().Substring(0, 8);
    public string Text { get; set; } = "";
    public string? Image { get; set; }
    public List<QuizChoice> Answers { get; set; } = new();

    /// <summary>Several correct answers: the student ticks boxes instead of choosing one.</summary>
    public bool Multiple { get; set; }

    /// <summary>What the question is worth (<see cref="PointChoices"/>).</summary>
    public double Points { get; set; } = 1;

    /// <summary>The answers the students see: those with a text or a picture.</summary>
    public List<QuizChoice> Filled() => Answers.Where(a => !string.IsNullOrWhiteSpace(a.Text) || a.Image is not null).ToList();

    /// <summary>A copy with new ids, so that a question imported twice (or exported and imported back) stays distinct.</summary>
    public QuizQuestion Clone() => new()
    {
        Text = Text,
        Image = Image,
        Multiple = Multiple,
        Points = Points,
        Answers = Answers.Select(a => new QuizChoice { Text = a.Text, Image = a.Image, Correct = a.Correct }).ToList(),
    };
}

public sealed class Quiz
{
    public string Title { get; set; } = "اختبار";
    public bool ShuffleAnswers { get; set; } = true;

    /// <summary>Show the score to the student right after they finish.</summary>
    public bool ShowScore { get; set; } = true;

    /// <summary>Time allowed, in minutes; 0 = no limit. The teacher can add time during the quiz.</summary>
    public int DurationMinutes { get; set; }

    /// <summary>Several correct answers, only some of them ticked (and no wrong one): half the points, else 0.</summary>
    public bool HalfIfMissing { get; set; }

    /// <summary>Several correct answers, all of them ticked plus a wrong one: half the points, else 0.</summary>
    public bool HalfIfWrong { get; set; }
    public List<QuizQuestion> Questions { get; set; } = new();

    public double MaxPoints => Questions.Sum(q => q.Points);

    /// <summary>Returns what is missing before the quiz can be sent, or null.</summary>
    public string? Problem()
    {
        if (Questions.Count == 0) return "أضف سؤالاً واحداً على الأقل.";
        if (DurationMinutes < 0 || DurationMinutes > QuizSession.MaxMinutes) return $"مدة الاختبار: من 0 (بدون حد) إلى {QuizSession.MaxMinutes} دقيقة.";
        for (int i = 0; i < Questions.Count; i++)
        {
            var q = Questions[i];
            var n = $"السؤال {i + 1}: ";
            if (string.IsNullOrWhiteSpace(q.Text) && q.Image is null) return n + "اكتب نص السؤال أو أضف صورة.";
            var filled = q.Filled();
            if (filled.Count < 2) return n + "يلزم جوابان على الأقل.";
            if (q.Multiple && filled.Count(a => a.Correct) == 0) return n + "حدد إجابة صحيحة واحدة على الأقل.";
            if (!q.Multiple && filled.Count(a => a.Correct) != 1) return n + "حدد جواباً صحيحاً واحداً.";
            if (!QuizQuestion.PointChoices.Contains(q.Points)) return n + "اختر نقاط السؤال: 0.5 أو 1 أو 1.5 أو 2.";
        }
        return null;
    }

    /// <summary>
    /// Points earned for the answers ticked. One correct answer: all or nothing. Several: all the correct ones and
    /// nothing else = full points; only some of the correct ones, or all of them plus a wrong one = half or 0, as the
    /// teacher chose; both mistakes at once, or every answer ticked = 0.
    /// </summary>
    public double Grade(QuizQuestion q, ICollection<string>? ticked, out QuizMark mark)
    {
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

    /// <summary>What the students receive: empty answers dropped, and no "correct" flags.</summary>
    public QuizStartPayload ToPayload(string quizId) => new()
    {
        QuizId = quizId,
        Title = Title,
        ShuffleAnswers = ShuffleAnswers,
        Questions = Questions.Select(q => new QuizQuestionPayload
        {
            Id = q.Id,
            Text = q.Text,
            Image = q.Image,
            Multiple = q.Multiple,
            Points = q.Points,
            Answers = q.Filled().Select(a => new QuizAnswerChoice { Id = a.Id, Text = a.Text, Image = a.Image }).ToList(),
        }).ToList(),
    };
}

/// <summary>What the teacher enters each time a quiz is sent (not stored in the quiz file).</summary>
public sealed class QuizSetup
{
    public static readonly string[] Kinds = { "فرض", "امتحان", "نشاط" };
    public static readonly int[] FontChoices = { 60, 70, 80, 90, 100, 115, 130, 150 };

    public string Kind { get; set; } = Kinds[0];
    public string ClassName { get; set; } = "";
    public string Group { get; set; } = "";
    public int FontPercent { get; set; } = 100;

    /// <summary>"فرض — 3 م 2 — الفوج 1"</summary>
    public string Describe() =>
        string.Join(" — ", new[] { Kind, ClassName, Group.Length == 0 ? "" : "الفوج " + Group }.Where(x => x.Length > 0));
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
            ShowScore = from.ShowScore,
            DurationMinutes = from.DurationMinutes,
            HalfIfMissing = from.HalfIfMissing,
            HalfIfWrong = from.HalfIfWrong,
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
    public QuizMark Mark { get => _mark; set => Set(ref _mark, value); }

    /// <summary>Points earned for this question.</summary>
    public double Points { get => _points; set => Set(ref _points, value); }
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
        for (int i = 0; i < quiz.Questions.Count; i++) Cells.Add(new QuizCell());
    }

    public StudentItem Pc { get; }
    public ObservableCollection<QuizCell> Cells { get; } = new();
    public double OutOf { get; }

    /// <summary>Question id → the answer ids ticked by the student (questions without any are left out).</summary>
    public Dictionary<string, List<string>> Answers { get; } = new();

    public string? Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(Status)); } }
    public bool Submitted { get => _submitted; set { if (Set(ref _submitted, value)) Raise(nameof(Status)); } }
    public double Score { get => _score; set { if (Set(ref _score, value)) Raise(nameof(ScoreText)); } }

    /// <summary>Submitted by the PC because the time ran out.</summary>
    public bool TimedOut { get => _timedOut; set { if (Set(ref _timedOut, value)) Raise(nameof(Status)); } }

    /// <summary>When the answers were handed in (local time).</summary>
    public DateTime? SubmittedAt { get; set; }

    public string ScoreText => QuizText.Fraction(Score, OutOf);

    public string Status =>
        Submitted ? (TimedOut ? "انتهى وقته" : "أنهى")
        : !Pc.Online ? "غير متصل"
        : Name is null ? "يكتب اسمه..."
        : $"يجيب ({Answers.Count}/{Cells.Count})";

    internal void Refresh() => Raise(nameof(Status));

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
    {
        Quiz = quiz;
        Setup = setup;
        Id = Crypto.NewNonce();
        StartedAt = DateTime.Now;
        if (quiz.DurationMinutes > 0) EndsAt = DateTime.UtcNow.AddMinutes(quiz.DurationMinutes);
        Report = new QuizReport(this);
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
        row = new QuizRow(pc, Quiz);
        Rows.Add(row);
        return row;
    }

    /// <summary>The quiz for one PC, with what that student already answered (resent after a reboot).</summary>
    public QuizStartPayload PayloadFor(QuizRow row)
    {
        var p = Quiz.ToPayload(Id);
        p.Kind = Setup.Kind;
        p.ClassName = Setup.ClassName;
        p.Group = Setup.Group;
        p.Acks = true;
        p.FontPercent = Setup.FontPercent;
        p.Name = row.Name ?? row.Pc.StudentNames; // the group's registered names, still to confirm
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
        var ids = answerIds.Where(id => question.Answers.Any(a => a.Id == id)).Distinct().ToList();
        if (!question.Multiple && ids.Count > 1) ids = ids.Take(1).ToList();
        if (ids.Count == 0) row.Answers.Remove(questionId);
        else row.Answers[questionId] = ids;
        var cell = row.Cells[index];
        cell.Points = Quiz.Grade(question, ids, out var mark);
        cell.Mark = mark;
        row.Score = row.Cells.Sum(c => c.Points);
        row.Refresh();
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
        row.Name = null;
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
        sb.Append("الحاسوب\tالاسم");
        for (int i = 0; i < Quiz.Questions.Count; i++)
            sb.Append("\tس").Append(i + 1).Append(" (").Append(QuizText.Number(Quiz.Questions[i].Points)).Append(')');
        sb.Append("\tالنتيجة\tمن\tعلى 20\r\n");
        foreach (var r in Rows)
        {
            sb.Append(Clean(r.Pc.DisplayName)).Append('\t').Append(Clean(r.Name ?? ""));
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

    /// <summary>The mark on the usual /20 scale.</summary>
    public static double OutOf20(double score, double outOf) => outOf > 0 ? Math.Round(score * 20 / outOf, 2) : 0;
}
