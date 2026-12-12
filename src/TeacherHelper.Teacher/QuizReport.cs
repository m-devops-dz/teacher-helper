using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// The quiz report, saved by itself in
/// Documents\قاعتي\تقارير الاختبارات\(date - kind, class, group - title)\:
/// النتائج.png (the class at a glance), النتائج.csv (Excel), one PDF per student in التلاميذ\ (A4 pages, the
/// questions in two columns: every answer ticked, the correct ones, the points; drawn once when the student hands in),
/// report.json (the same, for later use), and one long picture per student too when the teacher wants it
/// (<see cref="Pictures"/>: hard to print past 20 questions).
/// During the quiz only the CSV and JSON follow the answers (at most every 10 s); drawing the pages is slow (UI
/// thread) and made the app crawl with a class answering, so a student's pages are drawn when they hand in and the
/// class picture when the quiz ends or the teacher opens the report.
/// </summary>
public sealed partial class QuizReport
{
    public static string Root => Path.Combine(AppInfo.DocumentsDir, "تقارير الاختبارات"); // no-l10n

    readonly QuizSession _s;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly HashSet<QuizRow> _dirty = new();
    bool _summary;

    /// <summary>Report files of each student without the extension (.pdf, .png), to remove the old ones when the name changes.</summary>
    readonly Dictionary<QuizRow, string> _files = new();

    /// <summary>
    /// Students whose files show their answers as they are now: not drawn again by <see cref="SaveNow"/> (the end of
    /// the quiz, "open the report"). Drawing a whole class again froze slow PCs.
    /// </summary>
    readonly HashSet<QuizRow> _fresh = new();

    /// <summary>Also one long picture (PNG) per student, besides the PDF.</summary>
    public bool Pictures { get; set; }

    public QuizReport(QuizSession session)
    {
        _s = session;
        var name = $"{session.StartedAt.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture)} - " +
                   $"{session.Setup.Describe()} - {session.Quiz.Title}";
        Folder = Path.Combine(Root, QuizStore.SafeName(name, "quiz"));
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _ = SaveAsync();
        };
    }

    public string Folder { get; }
    string StudentsFolder => Path.Combine(Folder, "التلاميذ"); // no-l10n

    /// <summary>
    /// A name, an answer, a hand-in: saved within 10 s, once for a burst. The student's picture is drawn only once
    /// they handed in (and the class picture only after the end: late answers).
    /// </summary>
    public void Changed(QuizRow row)
    {
        if (_discarded) return;
        _fresh.Remove(row);
        if (row.Submitted || _s.EndedAt != default) _dirty.Add(row);
        if (_s.EndedAt != default) _summary = true;
        if (!_timer.IsEnabled) _timer.Start();
    }

    /// <summary>A PC taken out of the quiz: its picture goes, the rest is saved again.</summary>
    public void Removed(QuizRow row)
    {
        _dirty.Remove(row);
        if (_files.TryGetValue(row, out var old)) DeleteStudentFiles(old);
        _files.Remove(row);
        _fresh.Remove(row);
        if (!_timer.IsEnabled) _timer.Start();
    }

    /// <summary>Everything, now (end of the quiz, or the teacher opens the report): the students not drawn yet or changed since.</summary>
    public Task SaveNow()
    {
        if (_discarded) return Task.FromResult(0);
        _timer.Stop();
        foreach (var r in _s.Rows.Where(r => !_fresh.Contains(r))) _dirty.Add(r);
        _summary = true;
        return SaveAsync();
    }

    Task? _running;
    bool _again;
    bool _discarded;

    /// <summary>
    /// A quiz started by mistake (wrong quiz, kind or class) and ended at once: nothing more is saved and its folder
    /// goes to the recycle bin, so it never gives a student an empty report.
    /// </summary>
    public async Task DiscardAsync()
    {
        _discarded = true;
        _timer.Stop();
        _dirty.Clear();
        if (_running is { } running)
        {
            try { await running; }
            catch (Exception ex) { Log.Error("Quiz report save before discarding failed", ex); }
        }
        if (!Directory.Exists(Folder)) return;
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(Folder,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Log.Info($"Quiz report moved to the recycle bin: {Folder}");
        }
        catch (Exception ex)
        {
            Log.Error($"Could not move {Folder} to the recycle bin", ex);
        }
    }

    /// <summary>
    /// Only the drawing runs on the UI thread, one picture at a time with the dispatcher getting its turn in between
    /// (20 pictures in a row froze the window for seconds); encoding and writing the files run on the thread pool.
    /// Asked again while saving: it goes round once more when done.
    /// </summary>
    Task SaveAsync()
    {
        if (_running is not null)
        {
            _again = true;
            return _running;
        }
        return _running = RunSaveAsync();
    }

    async Task RunSaveAsync()
    {
        try
        {
            do
            {
                if (_discarded) return;
                _again = false;
                Directory.CreateDirectory(StudentsFolder);
                var rows = _dirty.ToList();
                _dirty.Clear();
                foreach (var row in rows)
                {
                    if (_discarded) return;
                    if (!_s.Rows.Contains(row)) continue; // taken out meanwhile
                    await SaveStudentAsync(row);
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
                if (_discarded) return;
                var numbered = Numbered();
                if (_summary)
                {
                    _summary = false;
                    var bitmap = ReportPainter.Render(ReportPainter.Summary(_s, numbered));
                    var summaryPath = Path.Combine(Folder, "النتائج.png"); // no-l10n
                    await Task.Run(() => ReportPainter.Write(bitmap, summaryPath));
                }
                _s.Export(Path.Combine(Folder, "النتائج.csv")); // no-l10n
                var file = ToFile(numbered);
                var jsonPath = Path.Combine(Folder, "report.json");
                await Task.Run(() => JsonFile.Save(jsonPath, file));
                Log.Info($"Quiz report saved: {Folder}");
            } while (_again);
        }
        catch (Exception ex)
        {
            Log.Error("Saving the quiz report failed", ex);
        }
        finally
        {
            _running = null;
        }
    }

    /// <summary>The students in alphabetical order (those who never typed their name last), numbered from 1.</summary>
    List<QuizRow> Numbered() =>
        _s.Rows.OrderBy(r => r.Name is null).ThenBy(r => r.Name ?? r.Pc.PcLabel, StringComparer.CurrentCulture).ToList();

    async Task SaveStudentAsync(QuizRow row)
    {
        _files.TryGetValue(row, out var old);
        if (row.Name is null)
        {
            if (old is not null) DeleteStudentFiles(old);
            _files.Remove(row);
            _fresh.Add(row);
            return;
        }
        _fresh.Add(row); // now: an answer coming in while drawing makes it stale again (Changed)
        var path = Path.Combine(StudentsFolder, QuizStore.SafeName($"{row.Name} ({row.Pc.PcLabel})", "student"));
        if (old is not null && old != path) DeleteStudentFiles(old);
        _files[row] = path;
        var pages = new List<BitmapSource>();
        foreach (var page in ReportPainter.StudentPages(_s, row))
        {
            pages.Add(ReportPainter.Render(page));
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
        var picture = Pictures ? ReportPainter.Render(ReportPainter.Student(_s, row)) : null;
        await Task.Run(() =>
        {
            PdfWriter.Write(path + ".pdf", pages.Select(p => new PdfPage(ReportPainter.Jpeg(p), p.PixelWidth, p.PixelHeight)).ToList());
            if (picture is not null) ReportPainter.Write(picture, path + ".png");
        });
    }

    static void DeleteStudentFiles(string pathWithoutExtension)
    {
        TryDelete(pathWithoutExtension + ".pdf");
        TryDelete(pathWithoutExtension + ".png");
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) { Log.Error($"Could not delete {path}", ex); }
    }

    ReportFile ToFile(List<QuizRow> rows)
    {
        var quiz = _s.Quiz;
        return new ReportFile
        {
            Title = quiz.Title,
            Kind = _s.Setup.Kind,
            ClassName = _s.Setup.ClassName,
            Group = _s.Setup.Group,
            Date = _s.StartedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            MaxPoints = quiz.MaxPoints,
            Roster = _s.Setup.Roster.Count > 0 ? _s.Setup.Roster.ToList() : null,
            Questions = quiz.Questions.Select((q, i) => new ReportQuestion
            {
                Number = i + 1,
                Text = q.Text,
                Points = q.Points,
                Multiple = q.Multiple,
                Kind = q.Kind.ToString(),
                Answers = q.Filled().Select(a => a.Text).ToList(),
                Correct = q.Kind switch
                {
                    QuizKind.Order => q.Filled().Select(a => a.Text).ToList(),
                    QuizKind.Gaps => q.Filled().Where(a => a.Gap != 0).OrderBy(a => a.Gap).Select(a => $"{a.Gap}: {a.Text}").ToList(),
                    _ => q.Filled().Where(a => a.Correct).Select(a => a.Text).ToList(),
                },
            }).ToList(),
            Students = rows.Select(r => new ReportStudent
            {
                Pc = r.Pc.PcLabel,
                Name = r.Name,
                File = _files.TryGetValue(r, out var file) ? Path.GetFileName(file) + ".pdf" : null,
                Submitted = r.Submitted,
                Status = r.Status,
                Score = r.Score,
                OutOf20 = QuizText.OutOf20(r.Score, r.OutOf),
                Answers = quiz.Questions.Select((q, i) => new ReportAnswer
                {
                    Question = i + 1,
                    Ticked = r.Answers.TryGetValue(q.Id, out var ids) ? Given(q, ids) : new List<string>(),
                    Points = r.Cells[i].Points,
                }).ToList(),
            }).ToList(),
        };
    }
}

public sealed partial class QuizReport
{
    /// <summary>What the student answered, as text: the answers ticked, the items in their order, or "gap: word".</summary>
    static List<string> Given(QuizQuestion q, List<string> ids)
    {
        var filled = q.Filled();
        string TextOf(string id) => filled.FirstOrDefault(a => a.Id == id)?.Text ?? "";
        return q.Kind switch
        {
            QuizKind.Order => ids.Select(TextOf).ToList(),
            QuizKind.Gaps => ids.Select(e => QuizKinds.TryParseGap(e, out int gap, out var id) ? $"{gap}: {TextOf(id)}" : e).ToList(),
            _ => filled.Where(a => ids.Contains(a.Id)).Select(a => a.Text).ToList(),
        };
    }
}

public sealed class ReportFile
{
    public string Title { get; set; } = "";
    public string Kind { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Group { get; set; } = "";
    public string Date { get; set; } = "";
    public double MaxPoints { get; set; }

    /// <summary>The class list of the school's marks file the names were picked from (null: typed freely, or older reports).</summary>
    public List<string>? Roster { get; set; }
    public List<ReportQuestion> Questions { get; set; } = new();
    public List<ReportStudent> Students { get; set; } = new();
}

public sealed class ReportQuestion
{
    public int Number { get; set; }
    public string Text { get; set; } = "";
    public double Points { get; set; }
    public bool Multiple { get; set; }

    /// <summary>Choice, Order or Gaps.</summary>
    public string Kind { get; set; } = "Choice";
    public List<string> Answers { get; set; } = new();
    public List<string> Correct { get; set; } = new();
}

public sealed class ReportStudent
{
    public string Pc { get; set; } = "";
    public string? Name { get; set; }

    /// <summary>The student's PDF in التلاميذ\ (null: not drawn yet, or a report older than 1.3.59).</summary>
    public string? File { get; set; }

    /// <summary>Handed in (false in reports older than 1.3.59: then <see cref="Status"/> and the answers tell).</summary>
    public bool Submitted { get; set; }
    public string Status { get; set; } = "";
    public double Score { get; set; }
    public double OutOf20 { get; set; }
    public List<ReportAnswer> Answers { get; set; } = new();
}

public sealed class ReportAnswer
{
    public int Question { get; set; }
    public List<string> Ticked { get; set; } = new();
    public double Points { get; set; }
}

/// <summary>Draws the report pages with WPF and saves them as PNG (1.5× for sharp text when printed or zoomed).</summary>
static partial class ReportPainter
{
    static readonly Brush Accent = Frozen(0x1E, 0x5A, 0xA8);
    static readonly Brush AccentLight = Frozen(0xEA, 0xF1, 0xFB);
    static readonly Brush Green = Frozen(0x2E, 0x9E, 0x62);
    static readonly Brush GreenLight = Frozen(0xE3, 0xF5, 0xEA);
    static readonly Brush Red = Frozen(0xD9, 0x53, 0x4F);
    static readonly Brush RedLight = Frozen(0xFB, 0xE6, 0xE5);
    static readonly Brush Orange = Frozen(0xE8, 0x9A, 0x2C);
    static readonly Brush OrangeLight = Frozen(0xFD, 0xF0, 0xDC);
    static readonly Brush Grey = Frozen(0x9A, 0x9A, 0x9A);
    static readonly Brush GreyLight = Frozen(0xEE, 0xEE, 0xEE);
    static readonly Brush Line = Frozen(0xE2, 0xE2, 0xE2);
    static readonly Brush Text = Frozen(0x22, 0x22, 0x22);
    static readonly Brush Muted = Frozen(0x6B, 0x6B, 0x6B);

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    const double Scale = 1.5;

    /// <summary>
    /// Lays the page out at its natural width (at most 2400 px) and saves it. The page is right-to-left inside a
    /// left-to-right root: a right-to-left root alone comes out mirrored in a RenderTargetBitmap.
    /// </summary>
    public static void Save(FrameworkElement page, string path) => Write(Render(page), path);

    /// <summary>The slow part that has to run on the UI thread: layout and drawing. The bitmap comes back frozen.</summary>
    public static BitmapSource Render(FrameworkElement page) => Render(page, Scale);

    /// <param name="scale">Pixels per layout unit: 1.5 to print, less for a screen (smaller files to send).</param>
    public static BitmapSource Render(FrameworkElement page, double scale)
    {
        page.FlowDirection = L.Flow;
        var root = new Border { Background = Brushes.White, Child = page, FlowDirection = FlowDirection.LeftToRight };
        TextElement.SetFontFamily(root, new FontFamily("Segoe UI, Tahoma"));
        TextElement.SetForeground(root, Text);
        root.Measure(new Size(2400, double.PositiveInfinity));
        var size = root.DesiredSize;
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(root);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>PNG encoding and the file: any thread (the bitmap is frozen).</summary>
    public static void Write(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var tmp = path + ".tmp";
        using (var file = File.Create(tmp)) encoder.Save(file);
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }

    // ---------------------------------------------------------------- the class

    public static FrameworkElement Summary(QuizSession s, List<QuizRow> rows)
    {
        var quiz = s.Quiz;
        var page = new StackPanel();
        page.Children.Add(Header(s, L.T("عدد الأسئلة: {0}    مجموع النقاط: {1}", quiz.Questions.Count, QuizText.Number(quiz.MaxPoints))));

        var grid = new Grid { Margin = new Thickness(24, 20, 24, 8) };
        void Column(double width) => grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        Column(40);
        Column(230);
        Column(120);
        foreach (var _ in quiz.Questions) Column(48);
        Column(96);
        Column(80);
        Column(110);
        for (int i = 0; i <= rows.Count; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        int col = 0;
        void Head(string text, string? sub = null)
        {
            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
            if (sub is not null) panel.Children.Add(new TextBlock { Text = sub, FontSize = 10.5, Foreground = Brushes.White, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Center });
            Put(grid, new Border { Background = Accent, Padding = new Thickness(4, 7, 4, 7), Child = panel }, 0, col++);
        }
        Head("#");
        Head(L.T("اسم التلميذ"));
        Head(L.T("الحاسوب"));
        for (int i = 0; i < quiz.Questions.Count; i++) Head(L.T("س") + (i + 1), QuizText.Number(quiz.Questions[i].Points));
        Head(L.T("المجموع"), L.T("من ") + QuizText.Number(quiz.MaxPoints));
        Head(L.T("على 20"));
        Head(L.T("الحالة"));

        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var stripe = r % 2 == 0 ? Brushes.White : Frozen(0xF7, 0xF9, 0xFC);
            col = 0;
            void Cell(UIElement child, Brush? background = null) =>
                Put(grid, new Border
                {
                    Background = background ?? stripe, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(6, 6, 6, 6), Child = child,
                }, r + 1, col++);
            Cell(Label((r + 1).ToString(), Muted, center: true));
            Cell(Label(row.Name ?? "—", Text, bold: true));
            Cell(Label(row.Pc.PcLabel, Muted));
            foreach (var c in row.Cells)
            {
                Cell(new Border
                {
                    Background = Fill(c.Mark), CornerRadius = new CornerRadius(4), Height = 26,
                    Child = Label(c.Mark == QuizMark.None ? "" : QuizText.Number(c.Points), Ink(c.Mark), bold: true, center: true),
                }, stripe);
            }
            Cell(Label(QuizText.Number(row.Score), Accent, bold: true, center: true, size: 15));
            Cell(Label(QuizText.Number(QuizText.OutOf20(row.Score, row.OutOf)), Text, bold: true, center: true, size: 15));
            Cell(Label(row.Status, Muted));
        }
        page.Children.Add(grid);

        var done = rows.Where(r => r.Submitted).ToList();
        var footer = done.Count == 0
            ? L.T("لم يُنهِ أي تلميذ الاختبار بعد.")
            : L.T("أنهى {0} من {1}    المعدل: {2} من {3}", done.Count, rows.Count, QuizText.Number(done.Average(r => r.Score)), QuizText.Number(quiz.MaxPoints)) +
              L.T(" ({0} من 20)", QuizText.Number(done.Average(r => QuizText.OutOf20(r.Score, r.OutOf)))) +
              L.T("    أعلى نتيجة: {0}    أدنى نتيجة: {1}", QuizText.Number(done.Max(r => r.Score)), QuizText.Number(done.Min(r => r.Score)));
        page.Children.Add(new TextBlock { Text = footer, Foreground = Muted, FontSize = 13, Margin = new Thickness(24, 6, 24, 6) });
        page.Children.Add(Legend());
        return page;
    }

    static UIElement Legend()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 4, 24, 20) };
        foreach (var mark in new[] { QuizMark.Correct, QuizMark.Partial, QuizMark.Wrong, QuizMark.None })
        {
            panel.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), Background = Fill(mark), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(new TextBlock { Text = Verdict(mark), Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        return panel;
    }

    // ---------------------------------------------------------------- one student

    public static FrameworkElement Student(QuizSession s, QuizRow row)
    {
        var quiz = s.Quiz;
        var page = new StackPanel { Width = 1000 };
        page.Children.Add(Header(s, null));
        page.Children.Add(Who(row));

        for (int i = 0; i < quiz.Questions.Count; i++)
        {
            var q = quiz.Questions[i];
            row.Answers.TryGetValue(q.Id, out var ticked);
            page.Children.Add(QuestionCard(i + 1, q, ticked ?? new List<string>(), row.Cells[i]));
        }
        page.Children.Add(Legend());
        return page;
    }

    /// <summary>The student's name, PC and hand-in time, and the mark.</summary>
    static UIElement Who(QuizRow row)
    {
        var who = new DockPanel { Margin = new Thickness(28, 20, 28, 8) };
        var mark = new Border
        {
            Background = Accent, CornerRadius = new CornerRadius(12), Padding = new Thickness(20, 8, 20, 8),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = QuizText.Fraction(row.Score, row.OutOf), FontSize = 30, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight },
                    new TextBlock { Text = L.T("على 20: {0}", QuizText.Number(QuizText.OutOf20(row.Score, row.OutOf))), FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
                },
            },
        };
        DockPanel.SetDock(mark, Dock.Right);
        who.Children.Add(mark);
        var handed = row.SubmittedAt is { } at ? L.T("سلّم على الساعة {0:HH:mm}", at) + (row.TimedOut ? L.T(" (انتهى الوقت)") : "") : row.Status;
        who.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = row.Name ?? "—", FontSize = 26, FontWeight = FontWeights.Bold },
                new TextBlock { Text = L.T("الحاسوب: {0}    {1}", row.Pc.PcLabel, handed), FontSize = 14, Foreground = Muted, Margin = new Thickness(0, 2, 0, 0) },
            },
        });
        return who;
    }

    /// <summary>A corrected question, drawn like the student's correction (<see cref="QuizCards"/>).</summary>
    internal static FrameworkElement QuestionCard(int number, QuizQuestion q, List<string> ticked, QuizCell cell, double pictureWidth = 880)
    {
        var images = new Dictionary<string, string>();
        var review = QuizReviews.Question(number, q, ticked, cell, images, new Dictionary<string, string>());
        return QuizCards.Card(review, QuizCards.Decoder(images), pictureWidth);
    }

    // ---------------------------------------------------------------- pieces

    static UIElement Header(QuizSession s, string? extra)
    {
        var lines = new StackPanel();
        lines.Children.Add(new TextBlock { Text = s.Quiz.Title, FontSize = 26, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
        var sub = s.Setup.Describe();
        sub = (sub.Length > 0 ? sub + "    " : "") + s.StartedAt.ToString("yyyy/MM/dd  HH:mm", CultureInfo.InvariantCulture);
        if (extra is not null) sub += "    " + extra;
        lines.Children.Add(new TextBlock { Text = sub, FontSize = 14, Foreground = Brushes.White, Opacity = 0.9, Margin = new Thickness(0, 4, 0, 0) });
        return new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(0x1E, 0x5A, 0xA8), Color.FromRgb(0x2F, 0x80, 0xD6), 0),
            Padding = new Thickness(28, 18, 28, 18), Child = lines,
        };
    }

    static Brush Fill(QuizMark mark) => mark switch
    {
        QuizMark.Correct => Green,
        QuizMark.Partial => Orange,
        QuizMark.Wrong => Red,
        _ => GreyLight,
    };

    static Brush Ink(QuizMark mark) => mark == QuizMark.None ? Muted : Brushes.White;

    static string Verdict(QuizMark mark) => mark switch
    {
        QuizMark.Correct => L.T("صحيح"),
        QuizMark.Partial => L.T("علامة جزئية"),
        QuizMark.Wrong => L.T("خطأ"),
        _ => L.T("بدون إجابة"),
    };

    static Border Pill(string text, Brush back, Brush ink) => new()
    {
        Background = back, CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(10, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center, Child = Label(text, ink, bold: true, size: 12),
    };

    static TextBlock Label(string text, Brush ink, bool bold = false, bool center = false, double size = 13.5) => new()
    {
        Text = text, Foreground = ink, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
        TextAlignment = center ? TextAlignment.Center : TextAlignment.Left,
    };

    static void Put(Grid grid, UIElement e, int row, int col)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        grid.Children.Add(e);
    }
}
