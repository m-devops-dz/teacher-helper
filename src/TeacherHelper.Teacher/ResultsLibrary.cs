using System.Globalization;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// The students' PDF reports saved by <see cref="QuizReport"/>, gathered by quiz title across every session (each group
/// of each class, make-up sessions with another class...), to hand them out in a later lesson.
/// </summary>
static class ResultsLibrary
{
    /// <summary>Class of a report saved without one.</summary>
    public static string NoClass => L.T("بدون قسم");

    /// <summary>Every quiz that has student reports, the latest first.</summary>
    public static List<ResultsQuiz> Scan()
    {
        var sessions = new List<ResultsSession>();
        if (Directory.Exists(QuizReport.Root))
        {
            foreach (var dir in Directory.GetDirectories(QuizReport.Root))
            {
                if (Load(dir) is { } s) sessions.Add(s);
            }
        }
        return sessions
            .GroupBy(s => QuizNames.Normalize(s.Report.Title))
            .Select(g => new ResultsQuiz(g.OrderBy(s => s.Date).ToList()))
            .Where(q => q.Entries.Count > 0)
            .OrderByDescending(q => q.Latest)
            .ToList();
    }

    static ResultsSession? Load(string dir)
    {
        var json = Path.Combine(dir, "report.json");
        if (!File.Exists(json)) return null;
        try
        {
            var report = JsonFile.Load<ReportFile>(json);
            if (string.IsNullOrWhiteSpace(report.Title)) return null;
            DateTime.TryParseExact(report.Date, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
            return new ResultsSession(dir, report, date);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not read {json}", ex);
            return null;
        }
    }

    /// <summary>
    /// Gives a student's report another name (a name typed wrong in the quiz): in report.json, and the PDF file.
    /// </summary>
    public static void Rename(ResultsEntry entry, string newName)
    {
        newName = string.Join(" ", newName.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        var session = entry.Session;
        var json = Path.Combine(session.Folder, "report.json");
        var report = JsonFile.Load<ReportFile>(json);
        var student = report.Students.FirstOrDefault(s => s.Name == entry.Student.Name && s.Pc == entry.Student.Pc)
            ?? throw new InvalidOperationException(L.T("لم يُعثر على التلميذ في التقرير"));
        var newFile = QuizStore.SafeName($"{newName} ({student.Pc})", "student") + ".pdf";
        var newPath = Path.Combine(Path.GetDirectoryName(entry.Pdf)!, newFile);
        if (!string.Equals(newPath, entry.Pdf, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(newPath)) throw new IOException(L.T("يوجد تقرير آخر باسم «{0}» على نفس الحاسوب", newName));
            File.Move(entry.Pdf, newPath);
        }
        Log.Info($"Report renamed: '{student.Name}' -> '{newName}' ({session.Folder})");
        student.Name = newName;
        student.File = newFile;
        JsonFile.Save(json, report);
    }
}

/// <summary>One quiz session's report.json.</summary>
public sealed class ResultsSession
{
    public ResultsSession(string folder, ReportFile report, DateTime date)
    {
        Folder = folder;
        Report = report;
        Date = date;
    }

    public string Folder { get; }
    public ReportFile Report { get; }
    public DateTime Date { get; }
    public string ClassName => string.IsNullOrWhiteSpace(Report.ClassName) ? ResultsLibrary.NoClass : Report.ClassName.Trim();
}

/// <summary>A student's report in one session.</summary>
public sealed class ResultsEntry
{
    public ResultsEntry(ResultsSession session, ReportStudent student, string pdf)
    {
        Session = session;
        Student = student;
        Pdf = pdf;
    }

    public ResultsSession Session { get; }
    public ReportStudent Student { get; }
    public string Pdf { get; }
    public string Name => Student.Name!.Trim();
    public string ClassName => Session.ClassName;

    /// <summary>
    /// The student answered (a session started by mistake and ended at once leaves an empty report with a mark of 0:
    /// the other report of the same student wins).
    /// </summary>
    public bool Answered => Student.Submitted || Student.Answers.Any(a => a.Ticked is { Count: > 0 });

    /// <summary>What the student picks: the name, with the date and PC when the class has the name twice.</summary>
    public string Label { get; set; } = "";

    /// <summary>Not in the class list of the school's marks file (typed wrong?); false when no list is known.</summary>
    public bool NotInRoster { get; set; }
}

/// <summary>Every report of one quiz title, one per student.</summary>
public sealed class ResultsQuiz
{
    public ResultsQuiz(List<ResultsSession> sessions)
    {
        Sessions = sessions;
        Title = sessions[sessions.Count - 1].Report.Title.Trim();
        Latest = sessions.Max(s => s.Date);

        var all = new List<ResultsEntry>();
        foreach (var s in sessions)
        {
            var folder = Path.Combine(s.Folder, "التلاميذ"); // no-l10n
            foreach (var st in s.Report.Students.Where(st => !string.IsNullOrWhiteSpace(st.Name)))
            {
                var file = st.File ?? QuizStore.SafeName($"{st.Name} ({st.Pc})", "student") + ".pdf";
                var pdf = Path.Combine(folder, file);
                if (File.Exists(pdf)) all.Add(new ResultsEntry(s, st, pdf));
            }
        }

        // The same name in the same class in several sessions: one student who took it again (a make-up, or a session
        // started by mistake). The best session wins: answered, then the latest. The same name twice in that one
        // session: two students (each gets a label with the PC).
        foreach (var name in all.GroupBy(e => e.ClassName + "\n" + QuizNames.Normalize(e.Name)))
        {
            var best = name.OrderByDescending(e => e.Answered).ThenByDescending(e => e.Session.Date).First();
            var kept = name.Where(e => e.Session == best.Session).ToList();
            foreach (var e in kept)
                e.Label = kept.Count > 1 ? $"{e.Name} — {e.Student.Pc}" : e.Name;
            Entries.AddRange(kept);
        }

        foreach (var cls in Entries.GroupBy(e => e.ClassName))
        {
            var roster = Sessions.Where(s => s.ClassName == cls.Key && s.Report.Roster is { Count: > 0 })
                .SelectMany(s => s.Report.Roster!).ToList();
            if (roster.Count == 0) continue;
            foreach (var e in cls) e.NotInRoster = !roster.Any(r => QuizNames.Same(r, e.Name));
        }
        Entries.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.CurrentCulture));
    }

    public string Title { get; }
    public DateTime Latest { get; }
    public List<ResultsSession> Sessions { get; }
    public List<ResultsEntry> Entries { get; } = new();

    public List<string> Classes => Entries.Select(e => e.ClassName).Distinct().OrderBy(c => c, StringComparer.CurrentCulture).ToList();

    /// <summary>"الفصل الثالث — 268 تقرير من 14 قسم (آخر جلسة 2026/11/22)"</summary>
    public string Label =>
        L.T("{0} — {1} تقرير من {2} قسم (آخر جلسة {3})", L.Iso(Title), Entries.Count, Classes.Count, Latest.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture));

    /// <summary>The class list of the school's marks file for that class, from the sessions that used it.</summary>
    public List<string> Roster(string className) =>
        Sessions.Where(s => s.ClassName == className && s.Report.Roster is { Count: > 0 })
            .SelectMany(s => s.Report.Roster!).Distinct().OrderBy(n => n, StringComparer.CurrentCulture).ToList();

    public ResultsEntry? Find(string className, string label) =>
        Entries.FirstOrDefault(e => e.ClassName == className && e.Label == label);

    public ResultsStartPayload Payload(string id) => new()
    {
        Id = id,
        Title = Title,
        Classes = Entries.GroupBy(e => e.ClassName)
            .OrderBy(g => g.Key, StringComparer.CurrentCulture)
            .Select(g => new ResultsClass { Name = g.Key, Names = g.Select(e => e.Label).ToList() })
            .ToList(),
    };
}

/// <summary>Reports being handed out to some PCs now.</summary>
public sealed class ResultsRun
{
    public static string WaitingText => L.T("توزيع النتائج...");
    public static string ReceivedPrefix => L.T("✓ استلم: ");
    public static string MissingPrefix => L.T("⚠ لا يوجد تقرير: ");

    public ResultsRun(ResultsQuiz quiz, IEnumerable<StudentItem> targets)
    {
        Quiz = quiz;
        Id = Crypto.NewNonce();
        Targets = new HashSet<StudentItem>(targets);
        Payload = quiz.Payload(Id);
    }

    public string Id { get; }
    public ResultsQuiz Quiz { get; }
    public HashSet<StudentItem> Targets { get; }
    public ResultsStartPayload Payload { get; }

    /// <summary>Every report sent (a student who asks again counts again).</summary>
    public List<Taken> Received { get; } = new();

    /// <summary>Reports being downloaded: file offer id → who asked.</summary>
    public Dictionary<string, Taken> Offers { get; } = new();

    /// <summary>Names asked for that have no report.</summary>
    public List<Taken> Missing { get; } = new();

    public sealed class Taken
    {
        public Taken(StudentItem pc, string className, string name)
        {
            Pc = pc;
            ClassName = className;
            Name = name;
            At = DateTime.Now;
        }

        public StudentItem Pc { get; }
        public string ClassName { get; }
        public string Name { get; }
        public DateTime At { get; }
    }
}
