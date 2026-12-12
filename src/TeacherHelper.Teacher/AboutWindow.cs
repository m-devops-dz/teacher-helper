using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>"About": version, and the Telegram channel and source code, each with a button to copy the link
/// (the teacher PC is often offline: the link can be opened later on a phone).</summary>
sealed class AboutWindow : Window
{
    public const string Telegram = "https://t.me/info_teacher_helper";
    public const string GitHub = "https://github.com/m-devops-dz/teacher-helper";

    AboutWindow(Window owner)
    {
        Owner = owner;
        Title = L.T("حول البرنامج");
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Background = Brushes.White;

        var v = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);
        var close = new Button { Content = L.T("إغلاق"), Width = 100, Padding = new Thickness(0, 5, 0, 5), IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
        Content = new Border { Padding = new Thickness(24, 20, 24, 16), Child = new StackPanel
        {
            MinWidth = 420,
            Children =
            {
                new TextBlock { Text = $"{L.AppName} {v}", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8)) },
                new TextBlock { Text = L.T("برنامج مجاني لإدارة قاعة الإعلاميات (ويندوز 7 إلى 11)."), Margin = new Thickness(0, 6, 0, 0) },
                new TextBlock { Text = L.T("عرض الشاشة يعتمد على FFmpeg: تُضغط الشاشة مرة واحدة وتُرسل لكل التلاميذ."), Foreground = Brushes.DimGray, Margin = new Thickness(0, 2, 0, 14) },
                LinkRow(L.T("قناة تلجرام (الأخبار والتحديثات):"), Telegram),
                LinkRow(L.T("الكود المصدري (GitHub):"), GitHub),
                close,
            },
        } };
    }

    static FrameworkElement LinkRow(string label, string url)
    {
        var link = new Hyperlink(new Run(url)) { NavigateUri = new Uri(url) };
        link.RequestNavigate += (_, e) =>
        {
            try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                Log.Error("Opening a link failed", ex);
                Dialogs.Warn(L.T("تعذر فتح المتصفح. انسخ الرابط وافتحه على حاسوب أو هاتف متصل بالإنترنت."));
            }
            e.Handled = true;
        };
        var copy = new Button { Content = L.T("نسخ"), Padding = new Thickness(10, 1, 10, 1), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(url);
                copy.Content = L.T("تم النسخ ✓");
            }
            catch (Exception ex)
            {
                Log.Error("Copying a link failed", ex);
            }
        };
        return new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 10),
            Children =
            {
                new TextBlock { Text = label, FontWeight = FontWeights.SemiBold },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 2, 0, 0),
                    Children = { new TextBlock(link) { FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center }, copy },
                },
            },
        };
    }

    public static void Open(Window owner) => new AboutWindow(owner).ShowDialog();
}
