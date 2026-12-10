using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Live results: one row per PC, one ✓ / ✗ square per question (in the teacher's order).</summary>
public partial class QuizResultsWindow : Window
{
    readonly TeacherController _ctl;
    readonly QuizSession _session;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    bool _stopped;

    public QuizResultsWindow(TeacherController controller, QuizSession session)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        _ctl = controller;
        _session = session;
        Title = "نتائج الاختبار — " + session.Quiz.Title;
        QuizTitle.Text = session.Quiz.Title + "   " + session.Setup.Describe();
        QuestionNumbers.ItemsSource = session.Quiz.Questions.Select((q, i) => new QuestionHeader
        {
            Number = i + 1,
            Tip = $"{QuizText.Number(q.Points)} ن" + QuizText.KindNote(q),
        }).ToList();
        UpdateFont();
        // Wide enough for every question at full size, as far as the screen allows (then the squares shrink).
        Width = Math.Min(Math.Max(Width, FixedColumns + 40 + session.Quiz.Questions.Count * (MaxCell + 2)), SystemParameters.WorkArea.Width - 20);
        Scroller.SizeChanged += (_, _) => FitCells();
        _view = new ListCollectionView(session.Rows);
        Rows.ItemsSource = _view;
        ApplySort();
        _timer.Tick += (_, _) =>
        {
            KeepSorted();
            UpdateSummary();
        };
        _timer.Start();
        UpdateSummary();
    }

    void UpdateSummary()
    {
        int done = _session.Rows.Count(r => r.Submitted);
        var finished = _session.Rows.Where(r => r.Submitted).ToList();
        var max = _session.Quiz.MaxPoints;
        var average = finished.Count > 0 ? $" — المعدل {QuizText.Number(finished.Average(r => r.Score))} من {QuizText.Number(max)}" : "";
        bool waiting = !_stopped && _session.Waiting;
        int named = _session.Rows.Count(r => r.Name is not null);
        Summary.Text = (_stopped ? "انتهى الاختبار — " : "") +
                       $"{_session.Quiz.Questions.Count} سؤال ({QuizText.Number(max)} نقطة) — " +
                       (waiting ? $"كتب اسمه {named} من {_session.Rows.Count}، اضغط «ابدأ الاختبار» عندما يكون الجميع جاهزاً"
                                : $"أنهى {done} من {_session.Rows.Count}{average}");
        BeginButton.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        BeginButton.Content = waiting && named >= _session.Rows.Count(r => r.Pc.Online) && named > 0 ? "ابدأ الاختبار (الجميع جاهز)" : "ابدأ الاختبار";
        RemoveOfflineButton.IsEnabled = !_stopped && _session.Rows.Any(r => r.CanRemove);
        UpdateTime();
    }

    async void Begin_Click(object sender, RoutedEventArgs e)
    {
        if (_stopped || !_session.Waiting || _ctl.Quiz != _session) return;
        var missing = _session.Rows.Where(r => r.Name is null && r.Pc.Online).ToList();
        if (missing.Count > 0 &&
            !Dialogs.Confirm($"{missing.Count} تلميذ لم يكتب اسمه بعد ({string.Join("، ", missing.Take(5).Select(r => r.Pc.PcLabel))}{(missing.Count > 5 ? "…" : "")}).\n" +
                             "البدء الآن؟ (يكتب اسمه ثم ينتقل إلى الأسئلة مباشرة)")) return;
        BeginButton.IsEnabled = false;
        try { await _ctl.BeginQuizAsync(); }
        finally { BeginButton.IsEnabled = true; }
        UpdateSummary();
    }

    // ---------------------------------------------------------------- square size: every question fits the width

    const double MaxCell = 26, MinCell = 14;

    /// <summary>Computer, name, score, status and the "⋯" button, plus the margins and the scroll bar.</summary>
    const double FixedColumns = 90 + 160 + 8 + 66 + 110 + 4 + 28 + 12 + SystemScrollBar;
    const double SystemScrollBar = 18;

    public static readonly DependencyProperty CellSizeProperty =
        DependencyProperty.Register(nameof(CellSize), typeof(double), typeof(QuizResultsWindow), new PropertyMetadata(MaxCell));
    public static readonly DependencyProperty CellSlotProperty =
        DependencyProperty.Register(nameof(CellSlot), typeof(double), typeof(QuizResultsWindow), new PropertyMetadata(MaxCell + 2));

    /// <summary>Side of a question's square.</summary>
    public double CellSize { get => (double)GetValue(CellSizeProperty); set => SetValue(CellSizeProperty, value); }

    /// <summary>Width a square takes with its margins (the question numbers over them).</summary>
    public double CellSlot { get => (double)GetValue(CellSlotProperty); set => SetValue(CellSlotProperty, value); }

    void FitCells()
    {
        int n = Math.Max(1, _session.Quiz.Questions.Count);
        double free = Scroller.ActualWidth - FixedColumns;
        double size = Math.Floor(Math.Max(MinCell, Math.Min(MaxCell, free / n - 2)));
        if (size == CellSize) return;
        CellSize = size;
        CellSlot = size + 2;
    }

    // ---------------------------------------------------------------- sorting (kept for the next quiz of this session)

    readonly ListCollectionView _view;
    static string? _sortBy; // null = the order the PCs were sent the quiz
    static bool _sortDescending;
    bool _showingSort;

    void SortHeader_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string by) return;
        if (_sortBy == by) _sortDescending = !_sortDescending;
        else SortBy(by);
        ApplySort();
    }

    /// <summary>Score: the best first. Status: who has not finished first.</summary>
    static void SortBy(string by)
    {
        _sortBy = by;
        _sortDescending = by == "score";
    }

    void SortBox_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_showingSort || (SortBox.SelectedItem as FrameworkElement)?.Tag is not string by || _view is null) return;
        SortBy(by);
        ApplySort();
    }

    void ApplySort()
    {
        _view.CustomSort = _sortBy is null ? null : new RowOrder(_sortBy, _sortDescending);
        string Arrow(string by) => _sortBy == by ? (_sortDescending ? " ▼" : " ▲") : "";
        PcHeader.Text = "الحاسوب" + Arrow("pc");
        NameHeader.Text = "اسم التلميذ" + Arrow("name");
        ScoreHeader.Text = "النتيجة" + Arrow("score");
        StatusHeader.Text = "الحالة" + Arrow("status");
        _showingSort = true;
        SortBox.SelectedItem = SortBox.Items.OfType<FrameworkElement>().FirstOrDefault(i => (string)i.Tag == (_sortBy ?? "pc"));
        _showingSort = false;
    }

    void RowMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Scores and names change during the quiz: the rows move once a second, only when the order changed.</summary>
    void KeepSorted()
    {
        if (_view.CustomSort is not IComparer order) return;
        var shown = _view.Cast<QuizRow>().ToList();
        var sorted = shown.ToList();
        sorted.Sort((a, b) => order.Compare(a, b));
        if (!shown.SequenceEqual(sorted)) _view.Refresh();
    }

    sealed class RowOrder : IComparer
    {
        readonly string _by;
        readonly int _d;
        public RowOrder(string by, bool descending) { _by = by; _d = descending ? -1 : 1; }

        public int Compare(object? x, object? y)
        {
            if (x is not QuizRow a || y is not QuizRow b) return 0;
            int c = _by switch
            {
                "score" => _d * a.Score.CompareTo(b.Score),
                // Not finished first (ascending): not connected, typing the name, waiting, the fewest answers, then done.
                "status" => _d * StatusRank(a).CompareTo(StatusRank(b)),
                // Names not typed yet at the end, either way.
                "name" => a.Name is null || b.Name is null ? (a.Name is null ? 1 : 0) - (b.Name is null ? 1 : 0)
                          : _d * NaturalComparer.Instance.Compare(a.Name, b.Name),
                _ => _d * NaturalComparer.Instance.Compare(a.Pc.PcLabel, b.Pc.PcLabel),
            };
            return c != 0 ? c : NaturalComparer.Instance.Compare(a.Pc.PcLabel, b.Pc.PcLabel);
        }

        static int StatusRank(QuizRow r) =>
            r.Submitted ? 10000 + (r.TimedOut ? 0 : 1)
            : !r.Pc.Online ? 0
            : r.Name is null ? 1
            : 2 + r.Answers.Count;
    }

    void Cell_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not QuizCell cell) return;
        new QuizQuestionWindow(_session, cell) { Owner = this }.Show();
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_stopped || (sender as FrameworkElement)?.Tag is not QuizRow row || !row.CanRemove) return;
        var what = row.Answers.Count > 0 || row.Submitted ? "\n(ستُحذف إجاباته أيضاً)" : "";
        if (!Dialogs.Confirm($"حذف «{row.Pc.PcLabel}» من الاختبار؟{what}")) return;
        _ctl.RemoveOfflineFromQuiz(new[] { row });
        UpdateSummary();
    }

    void RemoveOffline_Click(object sender, RoutedEventArgs e)
    {
        if (_stopped) return;
        var offline = _session.Rows.Where(r => r.CanRemove).ToList();
        if (offline.Count == 0) return;
        var answered = offline.Count(r => r.Answers.Count > 0 || r.Submitted);
        var what = answered > 0 ? $"\n({answered} منها فيها إجابات وستُحذف أيضاً)" : "";
        if (!Dialogs.Confirm($"حذف {offline.Count} حاسوب غير متصل من الاختبار؟{what}")) return;
        _ctl.RemoveOfflineFromQuiz(offline);
        UpdateSummary();
    }

    static readonly Brush TimeNormal = new SolidColorBrush(Color.FromRgb(0xEA, 0xF1, 0xFB));
    static readonly Brush TimeLow = new SolidColorBrush(Color.FromRgb(0xFD, 0xE2, 0xE1));

    void UpdateTime()
    {
        AddFiveButton.IsEnabled = AddTimeButton.IsEnabled = !_stopped && !_session.Waiting;
        if (_session.Waiting && !_stopped)
        {
            TimeLeft.Text = "بانتظار البدء" + (_session.Quiz.DurationMinutes > 0 ? $" — المدة {_session.Quiz.DurationMinutes} دقيقة" : "");
            TimeLeft.FontSize = 13;
            TimeBox.Background = TimeNormal;
            return;
        }
        if (_session.SecondsLeft is not { } left)
        {
            TimeLeft.Text = "بدون وقت محدد";
            TimeLeft.FontSize = 13;
            TimeBox.Background = TimeNormal;
            AddTimeButton.Content = "تحديد وقت...";
            return;
        }
        TimeLeft.FontSize = 17;
        TimeLeft.Text = left > 0 ? "الوقت المتبقي " + Clock(left) : "انتهى الوقت";
        TimeBox.Background = left <= 60 ? TimeLow : TimeNormal;
        AddTimeButton.Content = "إضافة وقت...";
    }

    /// <summary>"mm:ss" or "h:mm:ss" (digits joined by ":" keep their order in right-to-left text).</summary>
    static string Clock(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    async void AddFive_Click(object sender, RoutedEventArgs e) => await AddTimeAsync(5);

    async void AddTime_Click(object sender, RoutedEventArgs e)
    {
        var label = _session.EndsAt is null ? "مدة الاختبار من الآن (بالدقائق):" : "عدد الدقائق التي تضاف لكل التلاميذ:";
        var text = Dialogs.Ask(this, "وقت الاختبار", label, "5");
        if (text is null) return;
        if (!int.TryParse(text.Trim(), out int minutes) || minutes < 1 || minutes > QuizSession.MaxMinutes)
        {
            Dialogs.Warn($"اكتب عدداً من 1 إلى {QuizSession.MaxMinutes}.");
            return;
        }
        await AddTimeAsync(minutes);
    }

    async Task AddTimeAsync(int minutes)
    {
        if (_stopped || _ctl.Quiz != _session) return;
        await _ctl.AddQuizTimeAsync(minutes);
        UpdateSummary();
    }

    async void Resend_Click(object sender, RoutedEventArgs e)
    {
        if (_stopped || (sender as FrameworkElement)?.Tag is not QuizRow row) return;
        if (!row.Pc.Online)
        {
            Dialogs.Warn("هذا الحاسوب غير متصل؛ سيستلم الاختبار تلقائياً عند اتصاله.");
            return;
        }
        await _ctl.ResendQuizAsync(row, reset: false);
    }

    async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_stopped || (sender as FrameworkElement)?.Tag is not QuizRow row) return;
        if (!Dialogs.Confirm($"مسح اسم وإجابات «{row.Pc.PcLabel}» وإعادة الاختبار من البداية؟")) return;
        await _ctl.ResendQuizAsync(row, reset: true);
    }

    // ---------------------------------------------------------------- text size on the student PCs

    void UpdateFont()
    {
        var choices = QuizSetup.FontChoices;
        int percent = _session.Setup.FontPercent;
        FontText.Text = percent + "%";
        FontDownButton.IsEnabled = !_stopped && percent > choices.First();
        FontUpButton.IsEnabled = !_stopped && percent < choices.Last();
    }

    async void FontDown_Click(object sender, RoutedEventArgs e) => await StepFontAsync(-1);

    async void FontUp_Click(object sender, RoutedEventArgs e) => await StepFontAsync(1);

    async Task StepFontAsync(int step)
    {
        if (_stopped || _ctl.Quiz != _session) return;
        var choices = QuizSetup.FontChoices;
        int now = _session.Setup.FontPercent;
        // The nearest step in that direction (a size from an older setting may sit between two steps).
        var next = step < 0 ? choices.Where(c => c < now).DefaultIfEmpty(choices.First()).Max()
                            : choices.Where(c => c > now).DefaultIfEmpty(choices.Last()).Min();
        if (next == now) return;
        await _ctl.SetQuizFontAsync(next);
        UpdateFont();
    }

    /// <summary>Saves the report now and opens its folder.</summary>
    async void Report_Click(object sender, RoutedEventArgs e)
    {
        await _session.Report.SaveNow();
        try
        {
            Process.Start("explorer.exe", "\"" + _session.Report.Folder + "\"");
        }
        catch (Exception ex)
        {
            Dialogs.Warn("تعذر فتح مجلد التقرير: " + ex.Message);
        }
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var name = QuizStore.SafeName(_session.Quiz.Title, "quiz");
        var dlg = new SaveFileDialog
        {
            FileName = $"{name} {DateTime.Now:yyyy-MM-dd HH-mm}.csv",
            Filter = "Excel (CSV)|*.csv",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _session.Export(dlg.FileName);
        }
        catch (Exception ex)
        {
            Dialogs.Warn("تعذر الحفظ: " + ex.Message);
        }
    }

    /// <summary>The marks of the students who typed / picked their name, into the school's marks file.</summary>
    void Grades_Click(object sender, RoutedEventArgs e)
    {
        var entries = _session.Rows.Where(r => !string.IsNullOrWhiteSpace(r.Name)).Select(r => new GradeEntry
        {
            Name = r.Name!.Trim(), Score = r.Score, OutOf = r.OutOf, Status = r.Status, Finished = r.Submitted,
        }).ToList();
        var setup = _session.Setup;
        var last = _ctl.Settings.LastQuizSetup;
        var file = setup.RosterFile.Length > 0 ? setup.RosterFile : last?.RosterFile;
        var sheet = setup.RosterFile.Length > 0 ? setup.RosterSheet : last?.RosterSheet;
        GradesWindow.Show(this, entries, setup.Kind, file, sheet);
    }

    /// <summary>
    /// Each student who handed in (all who typed a name, once the quiz is over) sees their correction. Sent during the
    /// quiz, those still answering could read it on a neighbour's screen: the teacher is warned.
    /// </summary>
    async void Correction_Click(object sender, RoutedEventArgs e)
    {
        bool over = _stopped || _ctl.Quiz != _session;
        var ready = _session.Rows.Where(r => r.Name is not null && (r.Submitted || over)).ToList();
        if (ready.Count == 0)
        {
            Dialogs.Info("لم يُنهِ أي تلميذ الاختبار بعد.");
            return;
        }
        var online = ready.Where(r => r.Pc.Online).ToList();
        if (online.Count == 0)
        {
            Dialogs.Warn("حواسيب التلاميذ الذين أنهوا الاختبار غير متصلة الآن.");
            return;
        }
        var old = online.Where(r => !Version.TryParse(r.Pc.Version ?? "", out var v) || v < QuizReviewPayload.Since).ToList();
        int answering = over ? 0 : _session.Rows.Count(r => !r.Submitted && r.Pc.Online);
        var text = $"إرسال التصحيح إلى {online.Count} تلميذ؟\nيرى كل تلميذ على شاشته إجاباته (الصحيحة والخاطئة) والإجابات الصحيحة ونقاطه.\n" +
                   $"تُغلق الصفحة وحدها بعد {TeacherController.CorrectionMinutes} دقائق، أو عند إرسال اختبار جديد، أو بزر «إغلاق التصحيح».";
        if (answering > 0)
            text += $"\n\nتنبيه: {answering} تلميذ لم يُنهِ الاختبار بعد، وقد يرى التصحيح على شاشة زميله. الأفضل الإرسال بعد «إنهاء الاختبار».";
        if (ready.Count > online.Count) text += $"\n\n{ready.Count - online.Count} حاسوب غير متصل: لن يصله التصحيح.";
        if (old.Count > 0)
            text += $"\n\n{old.Count} حاسوب ببرنامج تلميذ أقدم من {QuizReviewPayload.Since} لا يعرض التصحيح ({string.Join("، ", old.Take(4).Select(r => r.Pc.PcLabel))}{(old.Count > 4 ? "…" : "")}): حدّثه أولاً.";
        if (!Dialogs.Confirm(text)) return;
        CorrectionButton.IsEnabled = false;
        var label = CorrectionButton.Content;
        CorrectionButton.Content = "جارٍ إرسال التصحيح...";
        try
        {
            int sent = await _ctl.SendCorrectionAsync(_session, online.Except(old).ToList());
            if (sent > 0) CloseCorrectionButton.Visibility = Visibility.Visible;
            if (sent < online.Count - old.Count) Dialogs.Warn($"وصل التصحيح إلى {sent} من {online.Count - old.Count} حاسوب.");
        }
        finally
        {
            CorrectionButton.Content = label;
            CorrectionButton.IsEnabled = true;
        }
    }

    async void CloseCorrection_Click(object sender, RoutedEventArgs e)
    {
        CloseCorrectionButton.IsEnabled = false;
        try { await _ctl.CloseCorrectionAsync(_session); }
        finally { CloseCorrectionButton.IsEnabled = true; }
    }

    async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_stopped) return;
        var offline = _session.Rows.Count(r => !r.Submitted && !r.Pc.Online);
        var note = offline == 0 ? "" : $"\n\n{offline} حاسوب غير متصل الآن: ما أجاب عنه التلميذ يُضاف إلى النتائج والتقرير عند عودة الاتصال (خلال ساعتين).";
        if (!Dialogs.Confirm("إنهاء الاختبار وإغلاقه عند كل التلاميذ؟\n(يمكنك حفظ النتائج بعد ذلك)" + note)) return;
        bool? discard = null;
        if (_session.EndedEarly && _session.AnyHandedIn)
        {
            // Nobody handed in: discarded without asking. Someone did within two minutes: rare, the teacher decides.
            discard = Dialogs.Confirm($"بدأ الاختبار منذ أقل من {QuizSession.MistakeTime.TotalMinutes:0} دقيقة.\n\n" +
                                      "هل بدأته بالخطأ (اختبار أو نوع أو قسم خطأ)؟\nنعم: حذف هذه الجلسة وتقريرها (إلى سلة المهملات)\nلا: الاحتفاظ بها");
        }
        if (await StopAsync(discard))
        {
            Dialogs.Info("حُذفت هذه الجلسة القصيرة وتقريرها (في سلة المهملات): لن يستلم أي تلميذ تقريراً فارغاً منها.");
            Close();
        }
    }

    /// <summary>Returns whether the session was discarded (started by mistake).</summary>
    async Task<bool> StopAsync(bool? discard = null)
    {
        _stopped = true;
        StopButton.IsEnabled = false;
        UpdateFont();
        bool discarded = _ctl.Quiz == _session && await _ctl.StopQuizAsync(discard);
        UpdateSummary();
        return discarded;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        bool stop = false;
        if (!_stopped && _ctl.Quiz == _session)
        {
            // Closing the window does not have to end the quiz: the "Quiz" button reopens it.
            var answer = Dialogs.YesNoCancel("هل تريد إنهاء الاختبار عند التلاميذ؟\n\nنعم: إنهاء الاختبار\nلا: إغلاق هذه النافذة فقط (يستمر الاختبار، زر «اختبار» يعيد فتحها)");
            if (answer == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            stop = answer == MessageBoxResult.Yes;
        }
        // Bring the dashboard back before this window goes: after the message box, Windows would otherwise hand the
        // activation to another program and the dashboard looked as if it had gone to the tray.
        (Owner as MainWindow)?.ShowDashboard();
        if (stop) await StopAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }

    /// <summary>Question number over its column, with its points as a tooltip.</summary>
    public sealed class QuestionHeader
    {
        public int Number { get; set; }
        public string Tip { get; set; } = "";
    }
}
