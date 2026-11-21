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
/// النتائج.png (the class at a glance), النتائج.csv (Excel), one picture per student in التلاميذ\ (every answer
/// ticked, the correct ones, the points) and report.json (the same, for later use).
/// During the quiz only the CSV and JSON follow the answers (at most every 10 s); drawing the pictures is slow (UI
/// thread) and made the app crawl with a class answering, so a student's picture is drawn when they hand in and the
/// class picture when the quiz ends or the teacher opens the report.
/// </summary>
public sealed partial class QuizReport
{
    public static string Root => Path.Combine(AppInfo.DocumentsDir, "تقارير الاختبارات");

    readonly QuizSession _s;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly HashSet<QuizRow> _dirty = new();
    bool _summary;

    /// <summary>Picture file of each student, to remove the old one when the name changes.</summary>
    readonly Dictionary<QuizRow, string> _files = new();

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
    string StudentsFolder => Path.Combine(Folder, "التلاميذ");

    /// <summary>
    /// A name, an answer, a hand-in: saved within 10 s, once for a burst. The student's picture is drawn only once
    /// they handed in (and the class picture only after the end: late answers).
    /// </summary>
    public void Changed(QuizRow row)
    {
        if (row.Submitted || _s.EndedAt != default) _dirty.Add(row);
        if (_s.EndedAt != default) _summary = true;
        if (!_timer.IsEnabled) _timer.Start();
    }

    /// <summary>A PC taken out of the quiz: its picture goes, the rest is saved again.</summary>
    public void Removed(QuizRow row)
    {
        _dirty.Remove(row);
        if (_files.TryGetValue(row, out var old)) TryDelete(old);
        _files.Remove(row);
        if (!_timer.IsEnabled) _timer.Start();
    }

    /// <summary>Everything, now (end of the quiz, or the teacher opens the report).</summary>
    public Task SaveNow()
    {
        _timer.Stop();
        foreach (var r in _s.Rows) _dirty.Add(r);
        _summary = true;
        return SaveAsync();
    }

    Task? _running;
    bool _again;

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
                _again = false;
                Directory.CreateDirectory(StudentsFolder);
                var rows = _dirty.ToList();
                _dirty.Clear();
                foreach (var row in rows)
                {
                    if (!_s.Rows.Contains(row)) continue; // taken out meanwhile
                    await SaveStudentAsync(row);
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
                var numbered = Numbered();
                if (_summary)
                {
                    _summary = false;
                    var bitmap = ReportPainter.Render(ReportPainter.Summary(_s, numbered));
                    var summaryPath = Path.Combine(Folder, "النتائج.png");
                    await Task.Run(() => ReportPainter.Write(bitmap, summaryPath));
                }
                _s.Export(Path.Combine(Folder, "النتائج.csv"));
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
            if (old is not null) TryDelete(old);
            _files.Remove(row);
            return;
        }
        var path = Path.Combine(StudentsFolder, QuizStore.SafeName($"{row.Name} ({row.Pc.PcLabel})", "student") + ".png");
        if (old is not null && old != path) TryDelete(old);
        var bitmap = ReportPainter.Render(ReportPainter.Student(_s, row));
        _files[row] = path;
        await Task.Run(() => ReportPainter.Write(bitmap, path));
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
static class ReportPainter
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
    public static BitmapSource Render(FrameworkElement page)
    {
        page.FlowDirection = FlowDirection.RightToLeft;
        var root = new Border { Background = Brushes.White, Child = page, FlowDirection = FlowDirection.LeftToRight };
        TextElement.SetFontFamily(root, new FontFamily("Segoe UI, Tahoma"));
        TextElement.SetForeground(root, Text);
        root.Measure(new Size(2400, double.PositiveInfinity));
        var size = root.DesiredSize;
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * Scale), (int)Math.Ceiling(size.Height * Scale),
            96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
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
        page.Children.Add(Header(s, $"عدد الأسئلة: {quiz.Questions.Count}    مجموع النقاط: {QuizText.Number(quiz.MaxPoints)}"));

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
        Head("اسم التلميذ");
        Head("الحاسوب");
        for (int i = 0; i < quiz.Questions.Count; i++) Head("س" + (i + 1), QuizText.Number(quiz.Questions[i].Points));
        Head("المجموع", "من " + QuizText.Number(quiz.MaxPoints));
        Head("على 20");
        Head("الحالة");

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
            ? "لم يُنهِ أي تلميذ الاختبار بعد."
            : $"أنهى {done.Count} من {rows.Count}    المعدل: {QuizText.Number(done.Average(r => r.Score))} من {QuizText.Number(quiz.MaxPoints)}" +
              $" ({QuizText.Number(done.Average(r => QuizText.OutOf20(r.Score, r.OutOf)))} من 20)" +
              $"    أعلى نتيجة: {QuizText.Number(done.Max(r => r.Score))}    أدنى نتيجة: {QuizText.Number(done.Min(r => r.Score))}";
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

        // Name and mark
        var who = new DockPanel { Margin = new Thickness(28, 20, 28, 8) };
        var mark = new Border
        {
            Background = Accent, CornerRadius = new CornerRadius(12), Padding = new Thickness(20, 8, 20, 8),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = QuizText.Fraction(row.Score, row.OutOf), FontSize = 30, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight },
                    new TextBlock { Text = $"على 20: {QuizText.Number(QuizText.OutOf20(row.Score, row.OutOf))}", FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
                },
            },
        };
        DockPanel.SetDock(mark, Dock.Right);
        who.Children.Add(mark);
        var handed = row.SubmittedAt is { } at ? $"سلّم على الساعة {at:HH:mm}" + (row.TimedOut ? " (انتهى الوقت)" : "") : row.Status;
        who.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = row.Name ?? "—", FontSize = 26, FontWeight = FontWeights.Bold },
                new TextBlock { Text = $"الحاسوب: {row.Pc.PcLabel}    {handed}", FontSize = 14, Foreground = Muted, Margin = new Thickness(0, 2, 0, 0) },
            },
        });
        page.Children.Add(who);

        for (int i = 0; i < quiz.Questions.Count; i++)
        {
            var q = quiz.Questions[i];
            row.Answers.TryGetValue(q.Id, out var ticked);
            page.Children.Add(QuestionCard(i + 1, q, ticked ?? new List<string>(), row.Cells[i]));
        }
        page.Children.Add(Legend());
        return page;
    }

    internal static UIElement QuestionCard(int number, QuizQuestion q, List<string> ticked, QuizCell cell)
    {
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var result = new Border
        {
            Background = Fill(cell.Mark), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 3, 12, 3),
            Child = Label($"{Verdict(cell.Mark)}    {QuizText.Fraction(cell.Points, q.Points)}", Ink(cell.Mark), bold: true),
        };
        DockPanel.SetDock(result, Dock.Left);
        top.Children.Add(result);
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new TextBlock { Text = $"السؤال {number}", FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Accent, VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(Pill(QuizText.Number(q.Points) + " ن", AccentLight, Accent));
        if (q.Multiple && q.Kind == QuizKind.Choice) title.Children.Add(Pill("عدة إجابات صحيحة", OrangeLight, Orange));
        if (q.Kind == QuizKind.Order) title.Children.Add(Pill("ترتيب", OrangeLight, Orange));
        if (q.Kind == QuizKind.Gaps) title.Children.Add(Pill("ملء الفراغات", OrangeLight, Orange));
        top.Children.Add(title);

        var body = new StackPanel();
        body.Children.Add(top);
        if (!string.IsNullOrWhiteSpace(q.Text))
            body.Children.Add(new TextBlock { Text = q.Text, FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        if (q.Kind == QuizKind.Order)
        {
            if (Picture(q.Image, 140) is { } orderPicture) body.Children.Add(orderPicture);
            OrderLines(body, q, ticked);
            return Framed(body);
        }
        if (q.Kind == QuizKind.Gaps)
        {
            GapLines(body, q, ticked);
            return Framed(body);
        }
        if (Picture(q.Image, 140) is { } picture) body.Children.Add(picture);

        foreach (var a in q.Filled())
        {
            bool chosen = ticked.Contains(a.Id);
            Brush back = chosen ? (a.Correct ? GreenLight : RedLight) : Brushes.White;
            Brush border = a.Correct ? Green : chosen ? Red : Line;
            string sign = a.Correct ? "✔" : "✘";
            string note = chosen && a.Correct ? "اختارها — صحيحة"
                : chosen ? "اختارها — خاطئة"
                : a.Correct ? "إجابة صحيحة لم يخترها" : "";
            var line = new DockPanel();
            var box = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(q.Multiple ? 4 : 12), Margin = new Thickness(0, 0, 10, 0),
                BorderThickness = new Thickness(2), BorderBrush = chosen ? border : Grey,
                Background = chosen ? border : Brushes.White, VerticalAlignment = VerticalAlignment.Center,
                Child = Label(chosen ? sign : "", Brushes.White, bold: true, center: true, size: 13),
            };
            DockPanel.SetDock(box, Dock.Left);
            line.Children.Add(box);
            var noteText = new TextBlock { Text = note, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = a.Correct ? Green : Red, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            DockPanel.SetDock(noteText, Dock.Right);
            line.Children.Add(noteText);
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            if (Picture(a.Image, 70) is { } img) content.Children.Add(img);
            if (!string.IsNullOrWhiteSpace(a.Text)) content.Children.Add(new TextBlock { Text = a.Text, FontSize = 15, TextWrapping = TextWrapping.Wrap });
            line.Children.Add(content);
            body.Children.Add(new Border
            {
                Background = back, BorderBrush = border, BorderThickness = new Thickness(chosen || a.Correct ? 1.5 : 1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 3, 0, 3), Child = line,
            });
        }

        return Framed(body);
    }

    static Border Framed(UIElement body) => new()
    {
        BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
        Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(28, 8, 28, 8), Child = body,
    };

    /// <summary>A word and / or a picture, small.</summary>
    static UIElement CardContent(QuizChoice? card, double pictureHeight = 40)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (card is null)
        {
            panel.Children.Add(Label("—", Muted));
            return panel;
        }
        if (Picture(card.Image, pictureHeight) is { } img)
        {
            img.Margin = new Thickness(0, 0, 6, 0);
            panel.Children.Add(img);
        }
        if (!string.IsNullOrWhiteSpace(card.Text)) panel.Children.Add(new TextBlock { Text = card.Text, FontSize = 15, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    /// <summary>
    /// The student's order, each item by its two links (with the one before, with the one after; the start and the
    /// end of the list count): green = both right, orange = one, red = none (with its right place).
    /// </summary>
    static void OrderLines(StackPanel body, QuizQuestion q, List<string> given)
    {
        var filled = q.Filled();
        var links = Quiz.Parts(q, given);
        if (given.Count == 0)
        {
            body.Children.Add(new TextBlock { Text = "لم يرتب العناصر.", Foreground = Muted, FontSize = 14, Margin = new Thickness(0, 2, 0, 6) });
        }
        else
        {
            body.Children.Add(new TextBlock { Text = "ترتيب التلميذ:", FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 2, 0, 4) });
            var order = given.Select(id => filled.FirstOrDefault(a => a.Id == id)).Where(a => a is not null).Select(a => a!).ToList();
            for (int i = 0; i < order.Count; i++)
            {
                int right = filled.IndexOf(order[i]);
                bool before = i < links.Count && links[i], after = i + 1 < links.Count && links[i + 1];
                bool good = before && after, half = before != after;
                Brush ink = good ? Green : half ? Orange : Red;
                var line = new DockPanel();
                var badge = new Border
                {
                    Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 10, 0),
                    Background = ink, VerticalAlignment = VerticalAlignment.Center,
                    Child = Label((i + 1).ToString(), Brushes.White, bold: true, center: true, size: 12.5),
                };
                DockPanel.SetDock(badge, Dock.Left);
                line.Children.Add(badge);
                var note = new TextBlock
                {
                    Text = good ? (right == i ? "في مكانه" : "صحيح مع ما قبله وما بعده")
                        : before ? $"صحيح مع ما قبله فقط — مكانه الصحيح: {right + 1}"
                        : after ? $"صحيح مع ما بعده فقط — مكانه الصحيح: {right + 1}"
                        : $"في غير مكانه — مكانه الصحيح: {right + 1}",
                    FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                    Foreground = ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0),
                };
                DockPanel.SetDock(note, Dock.Right);
                line.Children.Add(note);
                line.Children.Add(CardContent(order[i], 50));
                body.Children.Add(new Border
                {
                    Background = good ? GreenLight : half ? OrangeLight : RedLight, BorderBrush = ink,
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 2, 0, 2), Child = line,
                });
            }
            // The mark counts the links, not "items in their place" (one item put first shifts all the others).
            int linked = links.Count(l => l), total = filled.Count + 1;
            body.Children.Add(new TextBlock
            {
                Text = linked == total ? "الترتيب صحيح."
                    : $"الروابط الصحيحة: {linked} من {total} (بين كل عنصرين، ومع بداية القائمة ونهايتها)؛ كل رابط صحيح جزءٌ من العلامة.",
                Foreground = Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
            });
        }
        body.Children.Add(new TextBlock
        {
            Text = "الترتيب الصحيح: " + string.Join("  ←  ", filled.Select((a, i) => $"{i + 1}. " + (string.IsNullOrWhiteSpace(a.Text) ? "(صورة)" : a.Text.Trim()))),
            Foreground = Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
        });
    }

    /// <summary>The gaps filled by the student: on the picture (green / red boxes), or one line per gap.</summary>
    static void GapLines(StackPanel body, QuizQuestion q, List<string> given)
    {
        var filled = q.Filled();
        var placed = new Dictionary<int, QuizChoice>();
        foreach (var entry in given)
            if (QuizKinds.TryParseGap(entry, out int gap, out var id) && filled.FirstOrDefault(a => a.Id == id) is { } card) placed[gap] = card;

        if (q.GapsOnImage && QuizImages.Decode(q.Image) is { } img)
        {
            double scale = Math.Min(1.5, Math.Min(880.0 / img.PixelWidth, 380.0 / img.PixelHeight));
            double w = img.PixelWidth * scale, h = img.PixelHeight * scale;
            var canvas = new Canvas { Width = w, Height = h, ClipToBounds = true };
            canvas.Children.Add(new Image { Source = img, Width = w, Height = h, Stretch = Stretch.Fill });
            foreach (var g in q.Gaps)
            {
                bool has = placed.TryGetValue(g.Number, out var card);
                bool right = has && Quiz.IsRightCard(q, g.Number, card!.Id);
                double bw = Math.Max(20, g.W * w), bh = Math.Max(20, g.H * h);
                var color = !has ? Grey : right ? Green : Red;
                var box = new Border
                {
                    Width = bw, Height = bh, Background = q.GapsKeepPicture ? Brushes.Transparent : Brushes.White, BorderThickness = new Thickness(2.5),
                    BorderBrush = color,
                    Child = q.GapsKeepPicture
                        // the button stays visible: only its number, matching the lines below
                        ? new Border
                        {
                            Background = color, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 0, 4, 1),
                            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-6, -8, 0, 0),
                            Child = Label(g.Number.ToString(CultureInfo.InvariantCulture), Brushes.White, bold: true, size: 11),
                        }
                        : has
                            ? new Viewbox { Margin = new Thickness(2), Child = CardContent(card, 64) }
                            : Label("؟", Grey, bold: true, center: true),
                };
                Canvas.SetLeft(box, g.X * w + (g.W * w - bw) / 2);
                Canvas.SetTop(box, g.Y * h + (g.H * h - bh) / 2);
                canvas.Children.Add(box);
            }
            body.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 2, 0, 8), Child = canvas });
        }
        else if (Picture(q.Image, 140) is { } picture) body.Children.Add(picture); // the text with its [1] [2] is above

        foreach (var gap in q.GapNumbers())
        {
            bool has = placed.TryGetValue(gap, out var card);
            bool right = has && Quiz.IsRightCard(q, gap, card!.Id);
            var line = new DockPanel();
            var number = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(0, 0, 10, 0),
                Background = !has ? GreyLight : right ? Green : Red, VerticalAlignment = VerticalAlignment.Center,
                Child = Label("الفراغ " + gap, has ? Brushes.White : Muted, bold: true, size: 12.5),
            };
            DockPanel.SetDock(number, Dock.Left);
            line.Children.Add(number);
            if (!right)
            {
                var correct = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                correct.Children.Add(Label("الصحيح: ", Green, bold: true, size: 12.5));
                correct.Children.Add(CardContent(filled.FirstOrDefault(a => a.Gap == gap), 30));
                DockPanel.SetDock(correct, Dock.Right);
                line.Children.Add(correct);
            }
            line.Children.Add(has ? CardContent(card, 34) : Label("لم يملأه", Muted));
            body.Children.Add(new Border
            {
                Background = !has ? Brushes.White : right ? GreenLight : RedLight, BorderBrush = !has ? Line : right ? Green : Red,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 2, 0, 2), Child = line,
            });
        }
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
        QuizMark.Correct => "صحيح",
        QuizMark.Partial => "علامة جزئية",
        QuizMark.Wrong => "خطأ",
        _ => "بدون إجابة",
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

    static Image? Picture(string? base64, double maxHeight) =>
        QuizImages.Decode(base64) is { } img
            ? new Image { Source = img, MaxHeight = maxHeight, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 6), FlowDirection = FlowDirection.LeftToRight }
            : null;

    static void Put(Grid grid, UIElement e, int row, int col)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        grid.Children.Add(e);
    }
}
