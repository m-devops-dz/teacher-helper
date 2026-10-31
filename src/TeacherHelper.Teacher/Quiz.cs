using System.Collections.ObjectModel;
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
    public string Id { get; set; } = Crypto.NewNonce().Substring(0, 8);
    public string Text { get; set; } = "";
    public string? Image { get; set; }
    public List<QuizChoice> Answers { get; set; } = new();
}

public sealed class Quiz
{
    public string Title { get; set; } = "اختبار";
    public bool ShuffleAnswers { get; set; } = true;

    /// <summary>Show the score to the student right after they finish.</summary>
    public bool ShowScore { get; set; } = true;

    /// <summary>Time allowed, in minutes; 0 = no limit. The teacher can add time during the quiz.</summary>
    public int DurationMinutes { get; set; }
    public List<QuizQuestion> Questions { get; set; } = new();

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
            var filled = q.Answers.Where(a => !string.IsNullOrWhiteSpace(a.Text) || a.Image is not null).ToList();
            if (filled.Count < 2) return n + "يلزم جوابان على الأقل.";
            if (filled.Count(a => a.Correct) != 1) return n + "حدد جواباً صحيحاً واحداً.";
        }
        return null;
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
            Answers = q.Answers.Where(a => !string.IsNullOrWhiteSpace(a.Text) || a.Image is not null)
                .Select(a => new QuizAnswerChoice { Id = a.Id, Text = a.Text, Image = a.Image }).ToList(),
        }).ToList(),
    };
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
        if (path is null)
        {
            var name = new string(quiz.Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
            path = Path.Combine(Folder, (name.Length == 0 ? "quiz" : name) + ".quiz");
        }
        JsonFile.Save(path, quiz);
        return path;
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

public enum QuizMark { None, Correct, Wrong }

public sealed class QuizCell : ObservableObject
{
    QuizMark _mark;
    public QuizMark Mark { get => _mark; set => Set(ref _mark, value); }
}

/// <summary>One student PC in the live results.</summary>
public sealed class QuizRow : ObservableObject
{
    string? _name;
    bool _submitted, _timedOut;
    int _score;

    public QuizRow(StudentItem pc, int questions)
    {
        Pc = pc;
        for (int i = 0; i < questions; i++) Cells.Add(new QuizCell());
    }

    public StudentItem Pc { get; }
    public ObservableCollection<QuizCell> Cells { get; } = new();

    /// <summary>Question id → answer id, as given by the student.</summary>
    public Dictionary<string, string> Answers { get; } = new();

    public string? Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(Status)); } }
    public bool Submitted { get => _submitted; set { if (Set(ref _submitted, value)) Raise(nameof(Status)); } }
    public int Score { get => _score; set { if (Set(ref _score, value)) Raise(nameof(ScoreText)); } }

    /// <summary>Submitted by the PC because the time ran out.</summary>
    public bool TimedOut { get => _timedOut; set { if (Set(ref _timedOut, value)) Raise(nameof(Status)); } }

    public string ScoreText => $"{Score} / {Cells.Count}";

    public string Status =>
        Submitted ? (TimedOut ? "انتهى وقته" : "أنهى")
        : !Pc.Online ? "غير متصل"
        : Name is null ? "يكتب اسمه..."
        : $"يجيب ({Answers.Count}/{Cells.Count})";

    internal void Refresh() => Raise(nameof(Status));
}

public sealed class QuizSession
{
    public const int MaxMinutes = 600;

    public QuizSession(Quiz quiz)
    {
        Quiz = quiz;
        Id = Crypto.NewNonce();
        if (quiz.DurationMinutes > 0) EndsAt = DateTime.UtcNow.AddMinutes(quiz.DurationMinutes);
    }

    public Quiz Quiz { get; }
    public string Id { get; }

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
        row = new QuizRow(pc, Quiz.Questions.Count);
        Rows.Add(row);
        return row;
    }

    /// <summary>The quiz for one PC, with what that student already answered (resent after a reboot).</summary>
    public QuizStartPayload PayloadFor(QuizRow row)
    {
        var p = Quiz.ToPayload(Id);
        p.Name = row.Name;
        p.SecondsLeft = SecondsLeft;
        p.Answers = new Dictionary<string, string>(row.Answers);
        return p;
    }

    public void Answer(QuizRow row, string questionId, string answerId)
    {
        int index = Quiz.Questions.FindIndex(q => q.Id == questionId);
        if (index < 0) return;
        var question = Quiz.Questions[index];
        var choice = question.Answers.FirstOrDefault(a => a.Id == answerId);
        if (choice is null) return;
        row.Answers[questionId] = answerId;
        row.Cells[index].Mark = choice.Correct ? QuizMark.Correct : QuizMark.Wrong;
        row.Score = row.Cells.Count(c => c.Mark == QuizMark.Correct);
        row.Refresh();
    }

    public void Reset(QuizRow row)
    {
        row.Answers.Clear();
        foreach (var c in row.Cells) c.Mark = QuizMark.None;
        row.Score = 0;
        row.Name = null;
        row.Submitted = false;
        row.TimedOut = false;
    }

    /// <summary>
    /// Results as a tab-separated UTF-16 file with the .csv extension: Excel opens it correctly in every
    /// language version (the ";" vs "," separator and Arabic text problems of plain CSV do not occur).
    /// </summary>
    public void Export(string path)
    {
        var sb = new StringBuilder();
        sb.Append("الحاسوب\tالاسم");
        for (int i = 1; i <= Quiz.Questions.Count; i++) sb.Append("\tس").Append(i);
        sb.Append("\tالنتيجة\tمن\r\n");
        foreach (var r in Rows)
        {
            sb.Append(Clean(r.Pc.DisplayName)).Append('\t').Append(Clean(r.Name ?? ""));
            foreach (var c in r.Cells) sb.Append('\t').Append(c.Mark == QuizMark.Correct ? "1" : c.Mark == QuizMark.Wrong ? "0" : "");
            sb.Append('\t').Append(r.Score).Append('\t').Append(r.Cells.Count).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), Encoding.Unicode);
    }

    static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
