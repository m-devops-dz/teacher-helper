using TeacherHelper.Shared;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace TeacherHelper.Teacher;

/// <summary>One question of the quiz with what one student ticked (green = correct, red = wrong), kept up to date while it is open.</summary>
public sealed class QuizQuestionWindow : Window
{
    readonly QuizCell _cell;
    readonly ContentControl _card = new();
    readonly TextBlock _where = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.RoyalBlue, Margin = new Thickness(28, 10, 28, 0) };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    string _shown = "";

    public QuizQuestionWindow(QuizSession session, QuizCell cell)
    {
        _cell = cell;
        Width = Math.Min(820, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(620, SystemParameters.WorkArea.Height - 20);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI");
        var row = cell.Row;
        Title = L.T("السؤال {0} — {1}", cell.Number, row.Name ?? row.Pc.PcLabel);

        var root = new DockPanel();
        DockPanel.SetDock(_where, Dock.Top);
        root.Children.Add(_where);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _card });
        Content = root;

        Refresh();
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    void Refresh()
    {
        var row = _cell.Row;
        _where.Text = row.Submitted ? L.T("سلّم الاختبار") : _cell.IsCurrent ? L.T("التلميذ على هذا السؤال الآن") : "";
        _where.Visibility = _where.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        row.Answers.TryGetValue(_cell.Question.Id, out var ticked);
        var key = $"{_cell.Mark}|{_cell.Points}|{string.Join(",", ticked ?? new List<string>())}";
        if (key == _shown) return;
        _shown = key;
        _card.Content = ReportPainter.QuestionCard(_cell.Number, _cell.Question, ticked ?? new List<string>(), _cell);
    }
}
