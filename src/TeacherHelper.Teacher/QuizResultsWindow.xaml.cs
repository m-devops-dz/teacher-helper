using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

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
            Tip = $"{QuizText.Number(q.Points)} ن" + (q.Multiple ? " — عدة إجابات صحيحة" : ""),
        }).ToList();
        UpdateFont();
        Rows.ItemsSource = session.Rows;
        _timer.Tick += (_, _) => UpdateSummary();
        _timer.Start();
        UpdateSummary();
    }

    void UpdateSummary()
    {
        int done = _session.Rows.Count(r => r.Submitted);
        var finished = _session.Rows.Where(r => r.Submitted).ToList();
        var max = _session.Quiz.MaxPoints;
        var average = finished.Count > 0 ? $" — المعدل {QuizText.Number(finished.Average(r => r.Score))} من {QuizText.Number(max)}" : "";
        Summary.Text = (_stopped ? "انتهى الاختبار — " : "") +
                       $"{_session.Quiz.Questions.Count} سؤال ({QuizText.Number(max)} نقطة) — أنهى {done} من {_session.Rows.Count}{average}";
        UpdateTime();
    }

    static readonly Brush TimeNormal = new SolidColorBrush(Color.FromRgb(0xEA, 0xF1, 0xFB));
    static readonly Brush TimeLow = new SolidColorBrush(Color.FromRgb(0xFD, 0xE2, 0xE1));

    void UpdateTime()
    {
        AddFiveButton.IsEnabled = AddTimeButton.IsEnabled = !_stopped;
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
        if (!Dialogs.Confirm($"مسح اسم وإجابات «{row.Pc.DisplayName}» وإعادة الاختبار من البداية؟")) return;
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
    void Report_Click(object sender, RoutedEventArgs e)
    {
        _session.Report.SaveNow();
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

    async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_stopped) return;
        var offline = _session.Rows.Count(r => !r.Submitted && !r.Pc.Online);
        var note = offline == 0 ? "" : $"\n\n{offline} حاسوب غير متصل الآن: ما أجاب عنه التلميذ يُضاف إلى النتائج والتقرير عند عودة الاتصال (خلال ساعتين).";
        if (!Dialogs.Confirm("إنهاء الاختبار وإغلاقه عند كل التلاميذ؟\n(يمكنك حفظ النتائج بعد ذلك)" + note)) return;
        await StopAsync();
    }

    async Task StopAsync()
    {
        _stopped = true;
        StopButton.IsEnabled = false;
        UpdateFont();
        if (_ctl.Quiz == _session) await _ctl.StopQuizAsync();
        UpdateSummary();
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
