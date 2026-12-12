using TeacherHelper.Shared;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TeacherHelper.Teacher;

/// <summary>
/// "Screen resolution..." (add-on, right-click on PCs): one resolution for the selected PCs (or all). Each PC takes the
/// nearest mode its screen supports; "keep" puts it back when a student changes it.
/// </summary>
sealed class ResolutionDialog : Window
{
    sealed class Choice
    {
        public Choice(int width, int height, string label)
        {
            Width = width;
            Height = height;
            Label = label;
        }

        public int Width { get; }
        public int Height { get; }
        public string Label { get; }
        public override string ToString() => Label;
    }

    static readonly Choice[] Choices =
    {
        new(0, 0, L.T("الدقة الأصلية للشاشة (الموصى بها)")),
        new(1024, 768, "1024 × 768"),
        new(1280, 720, "1280 × 720"),
        new(1280, 800, "1280 × 800"),
        new(1280, 1024, "1280 × 1024"),
        new(1366, 768, "1366 × 768"),
        new(1440, 900, "1440 × 900"),
        new(1600, 900, "1600 × 900"),
        new(1680, 1050, "1680 × 1050"),
        new(1920, 1080, "1920 × 1080"),
    };

    static int _lastChoice;
    static bool _lastKeep;

    ResolutionDialog(Window owner, TeacherController ctl, IReadOnlyList<StudentItem> targets, string description)
    {
        Owner = owner;
        Title = L.T("دقة الشاشة");
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Background = Brushes.White;

        var online = targets.Where(t => t.Online).ToList();
        var now = online.Where(t => t.ScreenWidth > 0)
            .GroupBy(t => $"{t.ScreenWidth}×{t.ScreenHeight}")
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key} ({g.Count()})");

        var box = new ComboBox { ItemsSource = Choices, SelectedIndex = _lastChoice, MinWidth = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) };
        var keep = new CheckBox { Content = L.T("إرجاعها تلقائياً إن غيّرها التلميذ"), IsChecked = _lastKeep, Margin = new Thickness(0, 4, 0, 4) };
        var apply = new Button { Content = L.T("تطبيق"), MinWidth = 100, Padding = new Thickness(10, 5, 10, 5), IsDefault = true, IsEnabled = online.Count > 0 };
        var cancel = new Button { Content = L.T("إلغاء"), MinWidth = 100, Padding = new Thickness(10, 5, 10, 5), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        apply.Click += async (_, _) =>
        {
            var c = (Choice)box.SelectedItem;
            _lastChoice = box.SelectedIndex;
            _lastKeep = keep.IsChecked == true;
            Close();
            await ctl.SetResolutionAsync(targets, c.Width, c.Height, _lastKeep);
        };

        Content = new Border { Padding = new Thickness(20, 16, 20, 16), Child = new StackPanel
        {
            MaxWidth = 460,
            Children =
            {
                new TextBlock { Text = L.T("{0} ({1} متصل)", description, online.Count), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) },
                new TextBlock { Text = L.T("الدقة الحالية: ") + (online.Count == 0 ? L.T("لا يوجد حاسوب متصل") : string.Join(L.T("، "), now)), Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = L.T("الدقة الجديدة:"), Margin = new Thickness(0, 12, 0, 0) },
                box,
                keep,
                new TextBlock
                {
                    Text = L.T("إن لم تدعم شاشة حاسوب هذه الدقة تُستعمل أقرب دقة لها. تبقى الدقة بعد إعادة التشغيل وبعد إلغاء تثبيت برنامج التلميذ؛ للرجوع اختر «الدقة الأصلية»."),
                    Foreground = Brushes.Gray, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
                },
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0), Children = { apply, cancel } },
            },
        } };
    }

    public static void Open(Window owner, TeacherController ctl, IReadOnlyList<StudentItem> targets, string description) =>
        new ResolutionDialog(owner, ctl, targets, description).ShowDialog();
}
