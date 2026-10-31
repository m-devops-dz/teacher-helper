using System.ComponentModel;
using System.Windows;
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
        QuizTitle.Text = session.Quiz.Title;
        QuestionNumbers.ItemsSource = Enumerable.Range(1, session.Quiz.Questions.Count).ToList();
        Rows.ItemsSource = session.Rows;
        _timer.Tick += (_, _) => UpdateSummary();
        _timer.Start();
        UpdateSummary();
    }

    void UpdateSummary()
    {
        int done = _session.Rows.Count(r => r.Submitted);
        var finished = _session.Rows.Where(r => r.Submitted).ToList();
        var average = finished.Count > 0 ? $" — المعدل {finished.Average(r => r.Score):0.#} / {_session.Quiz.Questions.Count}" : "";
        Summary.Text = (_stopped ? "انتهى الاختبار — " : "") +
                       $"{_session.Quiz.Questions.Count} سؤال — أنهى {done} من {_session.Rows.Count}{average}";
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

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var name = new string(_session.Quiz.Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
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
        if (!Dialogs.Confirm("إنهاء الاختبار وإغلاقه عند كل التلاميذ؟\n(يمكنك حفظ النتائج بعد ذلك)")) return;
        await StopAsync();
    }

    async Task StopAsync()
    {
        _stopped = true;
        StopButton.IsEnabled = false;
        if (_ctl.Quiz == _session) await _ctl.StopQuizAsync();
        UpdateSummary();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_stopped || _ctl.Quiz != _session) return;
        // Closing the window does not have to end the quiz: the "Quiz" button reopens it.
        var answer = Dialogs.YesNoCancel("هل تريد إنهاء الاختبار عند التلاميذ؟\n\nنعم: إنهاء الاختبار\nلا: إغلاق هذه النافذة فقط (يستمر الاختبار، زر «اختبار» يعيد فتحها)");
        if (answer == MessageBoxResult.Cancel) e.Cancel = true;
        else if (answer == MessageBoxResult.Yes) await StopAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }
}
