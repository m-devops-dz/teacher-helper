using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>One student's result, to write in the school's marks file.</summary>
public sealed class GradeEntry
{
    public string Name { get; set; } = "";
    public double Score { get; set; }
    public double OutOf { get; set; }
    public string Status { get; set; } = "";
    public bool Finished { get; set; }
}

/// <summary>
/// Puts the quiz marks (/20) in the فرض or اختبار column of the school's marks file: each student of the quiz is
/// matched with their row by name (the teacher can change it), the file is backed up, then only those cells change.
/// </summary>
sealed class GradesWindow : Window
{
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8));
    static readonly Brush Orange = new SolidColorBrush(Color.FromRgb(0xB4, 0x6B, 0x08));
    static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28));
    static readonly double[] Steps = { 0.25, 0.5, 0.01 };
    const string Nobody = "— لا تُكتب —";

    readonly List<GradeEntry> _entries;
    readonly string _kind;
    readonly TextBlock _file = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
    readonly ComboBox _sheet = new() { FontSize = 14, MinWidth = 200 };
    readonly ComboBox _column = new() { FontSize = 14, MinWidth = 160 };
    readonly ComboBox _step = new() { FontSize = 14, MinWidth = 90 };
    readonly Grid _table = new();
    readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    readonly Button _write, _open;
    readonly List<ComboBox> _targets = new();
    GradeBook? _book;
    bool _building;

    GradesWindow(Window owner, List<GradeEntry> entries, string kind, string? file, string? sheet)
    {
        _entries = entries;
        _kind = kind;
        Title = "النقاط في ملف المدرسة";
        Owner = owner;
        Width = Math.Min(820, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(680, SystemParameters.WorkArea.Height - 20);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        ShowInTaskbar = false;

        var top = new StackPanel();
        top.Children.Add(new TextBlock
        {
            Text = "تُكتب النقاط على 20 في الخانات فقط؛ لا يتغير شيء آخر في الملف (التنسيق، الأوراق، الحماية)، فيقبله موقع المدرسة. تُحفظ نسخة من الملف قبل الكتابة.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 10),
        });
        var browse = new Button { Content = "اختيار ملف...", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => Browse();
        var fileLine = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        fileLine.Children.Add(browse);
        fileLine.Children.Add(new TextBlock { Text = "الملف: ", VerticalAlignment = VerticalAlignment.Center });
        fileLine.Children.Add(_file);
        top.Children.Add(fileLine);

        var choices = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        choices.Children.Add(Labelled("الفوج:", _sheet));
        choices.Children.Add(Labelled("العمود:", _column));
        choices.Children.Add(Labelled("التقريب:", _step));
        top.Children.Add(choices);
        foreach (var s in Steps) _step.Items.Add(s == 0.01 ? "بدون" : "إلى " + QuizText.Number(s));
        _step.SelectedIndex = 0;
        var outOf = entries.Select(e => e.OutOf).DefaultIfEmpty(20).Max();
        if (Math.Abs(outOf - 20) > 1e-9)
            top.Children.Add(new TextBlock
            {
                Text = $"الاختبار على {QuizText.Number(outOf)} نقطة: النتيجة تُحوَّل إلى 20 ثم تُقرَّب.",
                Foreground = Orange, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
            });

        _write = new Button
        {
            Content = "كتابة النقاط في الملف", Padding = new Thickness(16, 6, 16, 6), IsDefault = true,
            Background = Accent, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
        };
        _write.Click += (_, _) => Write();
        _open = new Button { Content = "فتح الملف", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
        _open.Click += (_, _) => OpenFile();
        var close = new Button { Content = "إغلاق", IsCancel = true, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Children = { _write, _open, close } };

        var bottom = new StackPanel { Children = { _summary, buttons } };
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(new Border
        {
            Margin = new Thickness(0, 12, 0, 0), BorderBrush = Brushes.Gainsboro, BorderThickness = new Thickness(1), Background = Brushes.White,
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _table, Padding = new Thickness(6) },
        });
        Content = root;

        _sheet.SelectionChanged += (_, _) => { FillColumns(); Build(); };
        _column.SelectionChanged += (_, _) => Build();
        _step.SelectionChanged += (_, _) => Build();
        if (file is not null && File.Exists(file)) Load(file, sheet);
        else Loaded += (_, _) => { if (_book is null) Browse(); };
        UpdateFile();
    }

    static StackPanel Labelled(string label, Control control) => new()
    {
        Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 4),
        Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 6, 0) }, control },
    };

    void UpdateFile()
    {
        _file.Text = _book is null ? "لم يُختر ملف" : Path.GetFileName(_book.Path);
        _file.ToolTip = _book?.Path;
        _open.IsEnabled = _book is not null;
    }

    void Browse()
    {
        var dlg = new OpenFileDialog { Title = "ملف النقاط من موقع المدرسة", Filter = "Excel (*.xlsx)|*.xlsx" };
        if (_book is not null) dlg.InitialDirectory = Path.GetDirectoryName(_book.Path);
        if (dlg.ShowDialog(this) == true) Load(dlg.FileName, (_sheet.SelectedItem as GradeSheet)?.Name);
    }

    void Load(string path, string? sheet)
    {
        try
        {
            var book = GradeBook.Load(path);
            if (book.Sheets.Count == 0)
            {
                Dialogs.Warn("لم أجد في هذا الملف قائمة تلاميذ (سطر «اللقب» و«الاسم»).");
                return;
            }
            if (book.Sheets.All(s => s.Columns.Count == 0))
            {
                Dialogs.Warn("لم أجد في هذا الملف عمود «الفرض» أو «الاختبار».");
                return;
            }
            _book = book;
            _building = true;
            _sheet.Items.Clear();
            foreach (var s in book.Sheets) _sheet.Items.Add(s);
            // The sheet asked for, else the one with the most names of this quiz.
            _sheet.SelectedItem = book.Sheets.FirstOrDefault(s => s.Name == sheet)
                ?? book.Sheets.OrderByDescending(s => _entries.Count(e => s.Students.Any(st => st.IsNamed(e.Name)))).First();
            _building = false;
            FillColumns();
            Build();
        }
        catch (Exception ex)
        {
            _building = false;
            Log.Error($"Reading the marks file {path} failed", ex);
            Dialogs.Warn("تعذرت قراءة الملف: " + ex.Message);
        }
        UpdateFile();
    }

    void FillColumns()
    {
        if (_building) return;
        var previous = (_column.SelectedItem as GradeColumn)?.IsExam;
        _building = true;
        _column.Items.Clear();
        if (_sheet.SelectedItem is GradeSheet sheet)
        {
            foreach (var c in sheet.Columns) _column.Items.Add(c);
            // امتحان → the exam column; فرض (and the rest) → the test column.
            bool exam = previous ?? _kind == "امتحان";
            _column.SelectedItem = sheet.Columns.FirstOrDefault(c => c.IsExam == exam) ?? sheet.Columns.FirstOrDefault();
        }
        _building = false;
    }

    double Step => _step.SelectedIndex >= 0 ? Steps[_step.SelectedIndex] : 0.25;

    /// <summary>The mark on 20, rounded to the step chosen (nearest, halves up).</summary>
    double Mark(GradeEntry e)
    {
        var mark = e.OutOf > 0 ? e.Score * 20 / e.OutOf : 0;
        mark = Math.Round(mark / Step, MidpointRounding.AwayFromZero) * Step;
        return Math.Max(0, Math.Min(20, Math.Round(mark, 2)));
    }

    /// <summary>One line per student of the quiz: name, mark, the row it goes to (matched by name), what the file holds.</summary>
    void Build()
    {
        if (_building) return;
        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        _table.ColumnDefinitions.Clear();
        _targets.Clear();
        foreach (var w in new[] { 200.0, 70, 90, 260, 90 })
            _table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        var sheet = _sheet.SelectedItem as GradeSheet;
        var column = _column.SelectedItem as GradeColumn;

        void Cell(int row, int col, UIElement e)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            _table.Children.Add(e);
        }
        TextBlock Text(string t, Brush? color = null, bool bold = false) => new()
        {
            Text = t, Foreground = color ?? Brushes.Black, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 3, 4, 3),
        };

        _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(0, 0, Text("الاسم في الاختبار", Accent, true));
        Cell(0, 1, Text("على 20", Accent, true));
        Cell(0, 2, Text("الحالة", Accent, true));
        Cell(0, 3, Text("التلميذ في الملف", Accent, true));
        Cell(0, 4, Text("في الملف الآن", Accent, true));

        var used = new HashSet<GradeStudent>();
        var entries = _entries.OrderBy(e => e.Name, StringComparer.CurrentCulture).ToList();
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int r = i + 1;
            _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var nameText = Text(e.Name, bold: true);
            Cell(r, 0, nameText);
            Cell(r, 1, Text(QuizText.Number(Mark(e))));
            Cell(r, 2, Text(e.Status, e.Finished ? Brushes.DimGray : Orange));

            var combo = new ComboBox { Tag = e, Margin = new Thickness(2), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            combo.Items.Add(Nobody);
            var now = Text("");
            if (sheet is not null)
            {
                foreach (var s in sheet.Students) combo.Items.Add(s);
                var match = sheet.Students.FirstOrDefault(s => !used.Contains(s) && s.IsNamed(e.Name));
                if (match is not null) used.Add(match);
                combo.SelectedItem = (object?)match ?? Nobody;
            }
            else combo.SelectedIndex = 0;
            void ShowNow()
            {
                var st = combo.SelectedItem as GradeStudent;
                now.Text = st is not null && column is not null && st.Marks.TryGetValue(column.Letter, out var v) ? v : "";
                nameText.Foreground = st is null ? Orange : Brushes.Black;
                nameText.ToolTip = st is null ? "لم يُعثر على هذا الاسم في الملف: اختر التلميذ من القائمة" : null;
            }
            combo.SelectionChanged += (_, _) => { ShowNow(); Summarize(); };
            ShowNow();
            _targets.Add(combo);
            Cell(r, 3, combo);
            Cell(r, 4, now);
        }
        Summarize();
    }

    void Summarize()
    {
        var sheet = _sheet.SelectedItem as GradeSheet;
        var picked = _targets.Select(t => t.SelectedItem as GradeStudent).Where(s => s is not null).ToList();
        int unmatched = _targets.Count - picked.Count;
        int twice = picked.Count - picked.Distinct().Count();
        int without = sheet is null ? 0 : sheet.Students.Count(s => !picked.Contains(s));
        var parts = new List<string> { $"سيُكتب {picked.Distinct().Count()} نقطة." };
        if (unmatched > 0) parts.Add($"{unmatched} اسم بدون تلميذ في الملف (اختره من القائمة، وإلا لا تُكتب نقطته).");
        if (without > 0) parts.Add($"{without} تلميذ في الملف بدون نتيجة: تبقى خاناتهم كما هي.");
        if (twice > 0) parts.Add("نفس التلميذ مختار لاسمين!");
        _summary.Text = string.Join("  ", parts);
        _summary.Foreground = twice > 0 ? Red : unmatched > 0 ? Orange : Brushes.Black;
        _write.IsEnabled = _book is not null && _column.SelectedItem is not null && picked.Count > 0 && twice == 0;
    }

    void Write()
    {
        if (_book is null || _sheet.SelectedItem is not GradeSheet sheet || _column.SelectedItem is not GradeColumn column) return;
        var marks = new SortedDictionary<int, double>();
        int replaced = 0;
        foreach (var t in _targets)
        {
            if (t.SelectedItem is not GradeStudent st) continue;
            var mark = Mark((GradeEntry)t.Tag);
            marks[st.Row] = mark;
            if (st.Marks.TryGetValue(column.Letter, out var old) && old != mark.ToString("0.##", CultureInfo.InvariantCulture)) replaced++;
        }
        var question = $"كتابة {marks.Count} نقطة في عمود «{column.Header}» للفوج {sheet.Title}؟";
        if (replaced > 0) question += $"\n\n{replaced} منها تحل محل نقطة موجودة في الملف.";
        if (!Dialogs.Confirm(question)) return;
        try
        {
            var backup = GradeBook.Write(_book.Path, sheet, column, marks);
            Load(_book.Path, sheet.Name);
            Dialogs.Info($"تمت كتابة {marks.Count} نقطة في الملف.\n\nنسخة من الملف قبل التعديل:\n{backup}");
        }
        catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
        {
            Log.Error("Writing the marks file failed", ex);
            Dialogs.Warn("تعذرت الكتابة في الملف. إذا كان مفتوحاً في Excel فأغلقه ثم أعد المحاولة.\n\n" + ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error("Writing the marks file failed", ex);
            Dialogs.Warn("تعذرت الكتابة في الملف: " + ex.Message);
        }
    }

    void OpenFile()
    {
        if (_book is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(_book.Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dialogs.Warn("تعذر فتح الملف: " + ex.Message);
        }
    }

    public static void Show(Window owner, List<GradeEntry> entries, string kind, string? file, string? sheet)
    {
        if (entries.Count == 0)
        {
            Dialogs.Info("لا توجد نتائج بأسماء التلاميذ بعد.");
            return;
        }
        new GradesWindow(owner, entries, kind, file, sheet).ShowDialog();
    }
}
