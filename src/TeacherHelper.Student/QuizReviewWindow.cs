using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// The correction sent by the teacher after the quiz: the student's mark, then each question as a card (what they
/// answered, right and wrong, the right answers, the points), drawn here from the data (<see cref="QuizCards"/>, the
/// same cards as the teacher's report). In front when it arrives; the student closes it.
/// </summary>
sealed class QuizReviewWindow : Window
{
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8));

    public QuizReviewWindow(QuizReviewPayload review)
    {
        QuizId = review.QuizId;
        Title = L.T("تصحيح: ") + review.Title;
        WindowState = WindowState.Maximized;
        Topmost = true;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        Foreground = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22));
        Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8));

        var close = new Button
        {
            Content = L.T("إغلاق"), FontSize = 16, Padding = new Thickness(26, 6, 26, 7), VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.White, Foreground = Accent, FontWeight = FontWeights.SemiBold,
        };
        close.Click += (_, _) => Close();
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = L.T("تصحيح الاختبار: ") + review.Title, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
        if (review.Subtitle.Length > 0)
            titles.Children.Add(new TextBlock { Text = review.Subtitle, FontSize = 13, Foreground = Brushes.White, Opacity = 0.85 });
        var bar = new DockPanel { Margin = new Thickness(24, 10, 24, 10) };
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        // Closes by itself: a correction left open must not wait for the next group.
        if (review.CloseAfterMinutes > 0)
        {
            var left = new TextBlock { FontSize = 14, Foreground = Brushes.White, Opacity = 0.9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            DockPanel.SetDock(left, Dock.Right);
            bar.Children.Add(left);
            var since = System.Diagnostics.Stopwatch.StartNew();
            var limit = TimeSpan.FromMinutes(review.CloseAfterMinutes);
            void Tick()
            {
                var rest = limit - since.Elapsed;
                if (rest <= TimeSpan.Zero)
                {
                    _timer.Stop();
                    Log.Info("Quiz correction closed after its time");
                    Close();
                    return;
                }
                left.Text = L.T("يُغلق تلقائياً بعد {0}:{1:00}", (int)rest.TotalMinutes, rest.Seconds);
            }
            _timer.Tick += (_, _) => Tick();
            Tick();
            _timer.Start();
            Closed += (_, _) => _timer.Stop();
        }
        bar.Children.Add(titles);

        // Name and mark
        var who = new DockPanel { Margin = new Thickness(28, 16, 28, 8) };
        var mark = new Border
        {
            Background = Accent, CornerRadius = new CornerRadius(12), Padding = new Thickness(20, 8, 20, 8),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = Number(review.Points) + " / " + Number(review.OutOf), FontSize = 28, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight },
                    new TextBlock { Text = L.T("على 20: ") + Number(review.OutOf > 0 ? Math.Round(review.Points * 20 / review.OutOf, 2) : 0), FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
                },
            },
        };
        DockPanel.SetDock(mark, Dock.Right);
        who.Children.Add(mark);
        who.Children.Add(new TextBlock { Text = review.Name ?? "", FontSize = 26, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });

        var list = new StackPanel { MaxWidth = 1000, Margin = new Thickness(0, 8, 0, 24) };
        list.Children.Add(who);
        var images = QuizCards.Decoder(review.Images);
        foreach (var q in review.Questions)
        {
            try
            {
                list.Children.Add(QuizCards.Card(q, images));
            }
            catch (Exception ex)
            {
                Log.Error($"Quiz correction: question {q.Number} could not be shown", ex);
            }
        }

        var root = new DockPanel();
        var top = new Border { Background = Accent, Child = bar };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.VerticalOnly,
            Content = new Border { Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 1000, Margin = new Thickness(0, 16, 0, 16), Child = list },
        });
        Content = root;

        // In front once, then an ordinary window: the student may put it aside.
        Loaded += (_, _) =>
        {
            Native.ForceForeground(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            Topmost = false;
        };
    }

    public string QuizId { get; }

    readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    static string Number(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.CurrentCulture);
}
