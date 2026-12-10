using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// "Results" window: pick a quiz, and its students' PDF reports (all its sessions, every class) are handed out: each
/// PC shows "pick your class, type your name", the student's report lands on their desktop and opens. Started for one
/// group and ended before the next one, so the page never shows up in an ordinary lesson.
/// </summary>
sealed class ResultsWindow : Window
{
    static ResultsWindow? _open;

    readonly TeacherController _ctl;
    readonly Func<IReadOnlyList<StudentItem>> _targets;
    readonly Func<string> _targetText;
    readonly ComboBox _quizzes = new() { FontSize = 14, MinWidth = 420, Margin = new Thickness(6, 0, 6, 0) };
    readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0) };
    readonly StackPanel _unmatchedPanel = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock _unmatchedText = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0xB2, 0x5E, 0x00)) };
    readonly ListBox _unmatched = new() { Height = 110, Margin = new Thickness(0, 4, 0, 4), DisplayMemberPath = nameof(Row.Text) };
    readonly TextBlock _sendTo = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 6) };
    readonly Button _start = new() { Content = "بدء التوزيع", Padding = new Thickness(16, 6, 16, 6), FontWeight = FontWeights.SemiBold };
    readonly Button _stop = new() { Content = "إنهاء التوزيع", Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(8, 0, 0, 0) };
    readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 6), FontWeight = FontWeights.SemiBold };
    readonly ListView _log = new() { MinHeight = 150 };
    List<ResultsQuiz> _all = new();
    bool _busy;

    public static void Open(Window owner, TeacherController ctl, Func<IReadOnlyList<StudentItem>> targets, Func<string> targetText)
    {
        if (_open is null || !_open.IsLoaded)
        {
            _open = new ResultsWindow(owner, ctl, targets, targetText);
            _open.Show();
        }
        if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
        _open.Activate();
    }

    ResultsWindow(Window owner, TeacherController ctl, Func<IReadOnlyList<StudentItem>> targets, Func<string> targetText)
    {
        _ctl = ctl;
        _targets = targets;
        _targetText = targetText;
        Title = "توزيع النتائج على التلاميذ";
        Owner = owner;
        Width = Math.Min(900, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(680, SystemParameters.WorkArea.Height - 20);
        MinWidth = 600;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        var reload = new Button { Content = "تحديث", Padding = new Thickness(10, 2, 10, 2) };
        reload.Click += (_, _) => LoadQuizzes();
        var openFolder = new Button { Content = "مجلد التقارير", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0) };
        openFolder.Click += (_, _) =>
        {
            Directory.CreateDirectory(QuizReport.Root);
            System.Diagnostics.Process.Start("explorer.exe", "\"" + QuizReport.Root + "\"");
        };
        _quizzes.SelectionChanged += (_, _) => ShowQuiz();

        var rename = new Button { Content = "تصحيح الاسم...", Padding = new Thickness(10, 2, 10, 2), HorizontalAlignment = HorizontalAlignment.Left };
        rename.Click += (_, _) => RenameSelected();
        _unmatched.MouseDoubleClick += (_, _) => RenameSelected();
        _unmatchedPanel.Children.Add(_unmatchedText);
        _unmatchedPanel.Children.Add(_unmatched);
        _unmatchedPanel.Children.Add(rename);

        _start.Click += async (_, _) => await StartAsync();
        _stop.Click += async (_, _) => await StopAsync();

        var grid = new GridView();
        grid.Columns.Add(Column("الوقت", nameof(LogRow.Time), 70));
        grid.Columns.Add(Column("الحاسوب", nameof(LogRow.Pc), 130));
        grid.Columns.Add(Column("القسم", nameof(LogRow.ClassName), 120));
        grid.Columns.Add(Column("التلميذ", nameof(LogRow.Name), 220));
        grid.Columns.Add(Column("الحالة", nameof(LogRow.State), 160));
        _log.View = grid;

        var top = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "اختر الاختبار: تُجمع تقارير كل جلساته (كل الأفواج والأقسام والاستدراك)، ولكل تلميذ تقريره الذي فيه إجابات، أو الأحدث.", TextWrapping = TextWrapping.Wrap },
                new DockPanel
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    Children = { new TextBlock { Text = "الاختبار:", VerticalAlignment = VerticalAlignment.Center }, _quizzes, reload, openFolder },
                    LastChildFill = false,
                },
                _summary,
                _unmatchedPanel,
                _sendTo,
                new StackPanel { Orientation = Orientation.Horizontal, Children = { _start, _stop } },
                _state,
            },
        };
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel { Margin = new Thickness(16), Children = { top, _log } };

        _ctl.ResultsChanged += OnResultsChanged;
        Activated += (_, _) => UpdateState();
        LoadQuizzes();
        UpdateState();
    }

    static GridViewColumn Column(string header, string path, double width) =>
        new() { Header = header, Width = width, DisplayMemberBinding = new Binding(path) };

    void LoadQuizzes()
    {
        var selected = (_quizzes.SelectedItem as ComboBoxItem)?.Tag as ResultsQuiz;
        try
        {
            _all = ResultsLibrary.Scan();
        }
        catch (Exception ex)
        {
            Log.Error("Scanning the quiz reports failed", ex);
            _all = new List<ResultsQuiz>();
        }
        _quizzes.Items.Clear();
        foreach (var q in _all) _quizzes.Items.Add(new ComboBoxItem { Content = q.Label, Tag = q });
        var again = selected is null ? null : _all.FirstOrDefault(q => QuizNames.Same(q.Title, selected.Title));
        _quizzes.SelectedIndex = again is null ? (_all.Count > 0 ? 0 : -1) : _all.IndexOf(again);
        if (_all.Count == 0)
            _summary.Text = $"لا توجد تقارير اختبارات بعد في:\n{QuizReport.Root}";
        ShowQuiz();
    }

    ResultsQuiz? Selected => (_quizzes.SelectedItem as ComboBoxItem)?.Tag as ResultsQuiz;

    void ShowQuiz()
    {
        var q = Selected;
        _unmatchedPanel.Visibility = Visibility.Collapsed;
        if (q is null) return;
        var classes = q.Entries.GroupBy(e => e.ClassName).OrderBy(g => g.Key, StringComparer.CurrentCulture)
            .Select(g => $"{g.Key} ({g.Count()})");
        _summary.Text = $"{q.Entries.Count} تقرير من {q.Sessions.Count} جلسة.  الأقسام: {string.Join("، ", classes)}";

        var unmatched = q.Entries.Where(e => e.NotInRoster).ToList();
        _unmatched.Items.Clear();
        foreach (var e in unmatched)
            _unmatched.Items.Add(new Row(e, $"{e.ClassName}  —  {e.Name}  —  {e.Student.Pc}  —  {e.Session.Date.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)}"));
        if (unmatched.Count > 0)
        {
            _unmatchedText.Text = $"⚠ {unmatched.Count} اسماً غير موجود في قائمة القسم (ملف النقاط): ربما كُتب خطأ في الاختبار. صحّحه ليجده التلميذ بسهولة:";
            _unmatchedPanel.Visibility = Visibility.Visible;
        }
    }

    void RenameSelected()
    {
        var q = Selected;
        if (q is null || _unmatched.SelectedItem is not Row row)
        {
            Dialogs.Info("اختر اسماً من القائمة أولاً.");
            return;
        }
        if (_ctl.Results is not null)
        {
            Dialogs.Info("أنهِ التوزيع أولاً، ثم صحّح الاسم.");
            return;
        }
        var e = row.Entry;
        var roster = q.Roster(e.ClassName);
        var options = QuizNames.Close(roster, e.Name, 5);
        var choices = options.Concat(new[] { "كتابة الاسم بنفسي..." }).ToList();
        int pick = Dialogs.Choose(this, "تصحيح الاسم", $"«{e.Name}» ({e.ClassName}، {e.Student.Pc}).\nالاسم الصحيح:", choices);
        if (pick < 0) return;
        var name = pick < options.Count ? options[pick] : Dialogs.Ask(this, "تصحيح الاسم", "الاسم واللقب:", e.Name);
        if (string.IsNullOrWhiteSpace(name) || name!.Trim() == e.Name) return;
        try
        {
            ResultsLibrary.Rename(e, name);
        }
        catch (Exception ex)
        {
            Log.Error("Renaming a report failed", ex);
            Dialogs.Warn("تعذّر تصحيح الاسم: " + ex.Message);
            return;
        }
        LoadQuizzes();
    }

    async Task StartAsync()
    {
        var q = Selected;
        if (q is null || _busy) return;
        var targets = _targets().ToList();
        var online = targets.Where(t => t.Online).ToList();
        if (online.Count == 0)
        {
            Dialogs.Info("لا يوجد حاسوب متصل.");
            return;
        }
        var old = online.Where(t => !TeacherController.CanTakeResults(t)).ToList();
        if (old.Count == online.Count)
        {
            Dialogs.Warn($"برنامج التلميذ على كل الحواسيب المتصلة أقدم من {ResultsStartPayload.Since}: حدّثه أولاً (زر التحديث في الشريط الجانبي).");
            return;
        }
        _busy = true;
        UpdateState();
        try
        {
            await _ctl.StartResultsAsync(q, targets);
            if (old.Count > 0)
                Dialogs.Info($"{old.Count} حاسوب ببرنامج تلميذ قديم لا يعرض صفحة النتائج ({string.Join("، ", old.Take(4).Select(t => t.PcLabel))}{(old.Count > 4 ? "…" : "")}): حدّثه.");
        }
        finally
        {
            _busy = false;
            UpdateState();
        }
    }

    async Task StopAsync()
    {
        if (_ctl.Results is null || _busy) return;
        _busy = true;
        UpdateState();
        try { await _ctl.StopResultsAsync(); }
        finally
        {
            _busy = false;
            UpdateState();
        }
    }

    void OnResultsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnResultsChanged));
            return;
        }
        UpdateState();
    }

    void UpdateState()
    {
        var run = _ctl.Results;
        _sendTo.Text = run is null ? "سيظهر على: " + _targetText() : $"يجري توزيع «{run.Quiz.Title}» على {run.Targets.Count} حاسوب";
        _quizzes.IsEnabled = run is null && !_busy;
        _start.IsEnabled = run is null && !_busy && Selected is not null;
        _stop.IsEnabled = run is not null && !_busy;
        _log.Items.Clear();
        if (run is null)
        {
            _state.Text = "";
            return;
        }
        var rows = run.Received.Select(t => new LogRow(t, "✓ استلم"))
            .Concat(run.Missing.Select(t => new LogRow(t, "⚠ لا يوجد تقرير")))
            .OrderByDescending(r => r.At);
        foreach (var r in rows) _log.Items.Add(r);
        int names = run.Received.Select(t => t.ClassName + "\n" + t.Name).Distinct().Count();
        _state.Text = $"استلم {names} تلميذ" + (run.Missing.Count > 0 ? $"، و{run.Missing.Count} طلب بدون تقرير" : "") +
                      ".  اضغط «إنهاء التوزيع» قبل دخول الفوج التالي.";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _ctl.Results is null) return;
        var answer = Dialogs.YesNoCancel("التوزيع ما زال جارياً.\n\nنعم: إنهاء التوزيع (تُغلق الصفحة عند التلاميذ)\nلا: إغلاق هذه النافذة فقط (يستمر التوزيع، زر «النتائج» يعيد فتحها)");
        if (answer == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            return;
        }
        if (answer == MessageBoxResult.Yes) _ = _ctl.StopResultsAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        _ctl.ResultsChanged -= OnResultsChanged;
        if (_open == this) _open = null;
        base.OnClosed(e);
    }

    sealed class Row
    {
        public Row(ResultsEntry entry, string text)
        {
            Entry = entry;
            Text = text;
        }

        public ResultsEntry Entry { get; }
        public string Text { get; }
    }

    public sealed class LogRow
    {
        public LogRow(ResultsRun.Taken t, string state)
        {
            At = t.At;
            Time = t.At.ToString("HH:mm", CultureInfo.InvariantCulture);
            Pc = t.Pc.PcLabel;
            ClassName = t.ClassName;
            Name = t.Name;
            State = state;
        }

        public DateTime At { get; }
        public string Time { get; }
        public string Pc { get; }
        public string ClassName { get; }
        public string Name { get; }
        public string State { get; }
    }
}
