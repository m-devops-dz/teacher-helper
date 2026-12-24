using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Small always-on-top bar shown while the teacher's screen is being shown to students.</summary>
public partial class ShareBar : Window
{
    public ShareBar(int viewers)
    {
        InitializeComponent();
        Caption.Text = L.T("أنت تعرض شاشتك على {0} حاسوب", viewers);
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            // Keep the bar out of the stream itself (Windows 10 2004+; ignored on older systems).
            Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE);
            HwndSource.FromHwnd(h)?.AddHook(KeepEnabled);
        };
        ShowAllowClose(false);
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Top;
        };
    }

    const int WM_ENABLE = 0x000A;

    /// <summary>
    /// Any window the program opens modally (settings, send files, a message...) disables every other window of the
    /// program, this bar too: when that window was hidden behind other programs or under the minimized dashboard,
    /// "stop" could neither be clicked nor the bar moved, and the share could only be stopped from the tray icon.
    /// The bar refuses to be disabled.
    /// </summary>
    static IntPtr KeepEnabled(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_ENABLE && wParam == IntPtr.Zero) Native.EnableWindow(hwnd, true);
        return IntPtr.Zero;
    }

    public event Action? StopRequested;
    public event Action? OpenRequested;

    /// <summary>The teacher clicked the pointer button: argument = the wanted state.</summary>
    public event Action<bool>? CursorToggled;

    bool _cursorOn;

    /// <summary><paramref name="on"/>: wanted by the teacher; <paramref name="note"/>: why it is not in effect, if so.</summary>
    public void ShowCursor(bool on, string? note)
    {
        _cursorOn = on;
        CursorButton.Background = new SolidColorBrush(on && note is null ? Color.FromRgb(0x2E, 0x7D, 0x32)
            : on ? Color.FromRgb(0xC7, 0x8A, 0x00) : Color.FromRgb(0x55, 0x55, 0x55));
        CursorButton.ToolTip = (on
            ? L.T("حركة الفأرة الأنعم مفعّلة: مؤشر الفأرة يُرسَل منفصلاً عن الصورة. انقر للإيقاف.")
            : L.T("حركة الفأرة الأنعم متوقفة: مؤشر الفأرة داخل الصورة. انقر للتفعيل."))
            + (note is null ? "" : "\n" + note);
    }

    /// <summary>The teacher clicked the keyboard button: argument = the wanted state.</summary>
    public event Action<bool>? KeysToggled;

    bool _keysOn;

    public void ShowKeys(bool on)
    {
        _keysOn = on;
        KeysButton.Background = new SolidColorBrush(on ? Color.FromRgb(0x2E, 0x7D, 0x32) : Color.FromRgb(0x55, 0x55, 0x55));
        KeysButton.ToolTip = on
            ? L.T("الأزرار التي تضغطها تظهر على الشاشة. انقر للإيقاف.")
            : L.T("الأزرار التي تضغطها لا تظهر على الشاشة. انقر لإظهارها.");
    }

    void Keys_Click(object sender, RoutedEventArgs e) => KeysToggled?.Invoke(!_keysOn);

    /// <summary>The teacher clicked the close-permission button: argument = the wanted state.</summary>
    public event Action<bool>? AllowCloseToggled;

    bool _allowClose;

    public void ShowAllowClose(bool allow)
    {
        _allowClose = allow;
        AllowCloseButton.Background = new SolidColorBrush(allow ? Color.FromRgb(0x2E, 0x7D, 0x32) : Color.FromRgb(0x55, 0x55, 0x55));
        // Open lock: the shackle lifted on its left side.
        Shackle.Data = Geometry.Parse(allow ? "M4,5.5 A4,4 0 0 1 12,5.5 L12,9" : "M4,9 L4,5.5 A4,4 0 0 1 12,5.5 L12,9");
        AllowCloseButton.ToolTip = allow
            ? L.T("التلاميذ يستطيعون إغلاق العرض (زر «إغلاق العرض» أعلى شاشتهم). انقر للقفل: يعود العرض عند من أغلقه.")
            : L.T("التلاميذ لا يستطيعون إغلاق العرض. انقر للسماح لهم بإغلاقه بعد أن يفهموا المطلوب.");
    }

    void AllowClose_Click(object sender, RoutedEventArgs e) => AllowCloseToggled?.Invoke(!_allowClose);

    void Cursor_Click(object sender, RoutedEventArgs e) => CursorToggled?.Invoke(!_cursorOn);
    void Stop_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke();
    void Open_Click(object sender, RoutedEventArgs e) => OpenRequested?.Invoke();

    void Bar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
