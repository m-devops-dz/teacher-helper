using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Small always-on-top bar shown while the teacher's screen is being shown to students.</summary>
public partial class ShareBar : Window
{
    public ShareBar(int viewers)
    {
        InitializeComponent();
        Caption.Text = $"أنت تعرض شاشتك على {viewers} حاسوب";
        SourceInitialized += (_, _) =>
            // Keep the bar out of the stream itself (Windows 10 2004+; ignored on older systems).
            Native.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, Native.WDA_EXCLUDEFROMCAPTURE);
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Top;
        };
    }

    public event Action? StopRequested;
    public event Action? OpenRequested;

    void Stop_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke();
    void Open_Click(object sender, RoutedEventArgs e) => OpenRequested?.Invoke();

    void Bar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
