using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// One student's screen, live. By default view only: the teacher's mouse over the picture shows as a big pointer
/// on the student's screen (a click shows the pressed button in red). "Control" sends the mouse and keyboard.
/// "Actual size" shows the picture pixel for pixel (scrolling), for small text the fitted picture makes hard to read.
/// </summary>
sealed class StudentViewWindow : Window
{
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8));
    static readonly TimeSpan PointerInterval = TimeSpan.FromMilliseconds(50), MoveInterval = TimeSpan.FromMilliseconds(33);

    readonly TeacherController _ctl;
    readonly Image _image = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Cursor = Cursors.Arrow,
    };
    readonly TextBlock _status = new()
    {
        Foreground = Brushes.White, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Text = L.T("جارٍ الاتصال بحاسوب التلميذ..."),
    };
    readonly TextBlock _title = new() { Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>Whether the student PC confirmed "Control", or why its Windows ignores the input.</summary>
    readonly TextBlock _controlInfo = new()
    {
        Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        TextWrapping = TextWrapping.Wrap, MaxWidth = 520,
    };
    /// <summary>No answer to "Control" in time: the student program is too old to be controlled.</summary>
    readonly DispatcherTimer _answerTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly ToggleButton _control = new() { Content = L.T("التحكم بالحاسوب"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(4, 0, 4, 0) };
    readonly ToggleButton _actualSize = new() { Content = L.T("الحجم الحقيقي"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(4, 0, 4, 0),
        ToolTip = L.T("عرض الصورة بحجمها الحقيقي (أوضح للنص الصغير)، مع التمرير") };
    /// <summary>While controlling, the big pointer also shows on the student's screen (the class sees where the teacher clicks).</summary>
    readonly CheckBox _bigPointer = new()
    {
        Content = L.T("المؤشر الكبير أثناء التحكم"), Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 8, 0), ToolTip = L.T("يظهر المؤشر الكبير على شاشة التلميذ أيضاً أثناء التحكم بحاسوبه"),
    };
    /// <summary>This PC's screen is shown to the other students (<see cref="TeacherController.ExhibitAsync"/>).</summary>
    readonly ToggleButton _exhibit = new()
    {
        Content = L.T("عرض على الآخرين"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(4, 0, 4, 0),
        ToolTip = L.T("عرض شاشة هذا التلميذ بملء الشاشة على حواسيب باقي التلاميذ (يتوقف عند إغلاق هذه النافذة)"),
    };
    readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
    };
    // Input priority: the moves must not wait behind the pictures being drawn (StudentViewer draws at Background).
    readonly DispatcherTimer _timer = new(DispatcherPriority.Input) { Interval = PointerInterval };
    StudentItem _item;
    Point? _pendingMove;
    Point _last;
    string _button = PointerButton.None;
    bool _inside;
    WindowState _stateBeforeFull;

    public StudentViewWindow(TeacherController ctl, StudentItem item)
    {
        _ctl = ctl;
        _item = item;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        Background = Brushes.Black;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(1280, area.Width - 40);
        Height = Math.Min(800, area.Height - 40);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowState = WindowState.Maximized; // school screens are small: every pixel helps to read the student's text
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

        var bar = new DockPanel { Background = Accent, LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6) };
        buttons.Children.Add(_control);
        buttons.Children.Add(_bigPointer);
        buttons.Children.Add(_actualSize);
        buttons.Children.Add(_exhibit);
        buttons.Children.Add(BarButton(L.T("ملء الشاشة"), ToggleFullScreen));
        buttons.Children.Add(BarButton(L.T("قفل هذا الحاسوب"), async () => await _ctl.LockAsync(new[] { _item })));
        buttons.Children.Add(BarButton(L.T("إغلاق"), Close));
        DockPanel.SetDock(buttons, Dock.Left);
        bar.Children.Add(buttons);
        bar.Children.Add(new Border
        {
            Padding = new Thickness(12, 0, 12, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _title, _controlInfo } },
        });

        // The picture is never mirrored by the right-to-left layout (and neither are its coordinates).
        _scroll.Content = _image;
        var picture = new Grid { FlowDirection = FlowDirection.LeftToRight, Background = Brushes.Black, Children = { _scroll, _status } };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(picture);
        Content = root;

        _image.MouseMove += (_, e) => OnMove(e.GetPosition(_image));
        _image.MouseLeave += (_, _) => OnLeave();
        _image.MouseDown += OnMouseDown;
        _image.MouseUp += OnMouseUp;
        _image.MouseWheel += (_, e) =>
        {
            if (!Controlling) return;
            e.Handled = true; // the student's page scrolls, not this window
            _ctl.SendInput(_item, new InputPayload { Kind = InputKind.Wheel, Delta = e.Delta });
        };
        PreviewKeyDown += (_, e) => OnKey(e, up: false);
        PreviewKeyUp += (_, e) => OnKey(e, up: true);
        _control.Checked += (_, _) => SetControl(true);
        _control.Unchecked += (_, _) => SetControl(false);
        _bigPointer.IsChecked = _ctl.Settings.PointerWhileControlling;
        _bigPointer.Checked += (_, _) => SetBigPointer(true);
        _bigPointer.Unchecked += (_, _) => SetBigPointer(false);
        _actualSize.Checked += (_, _) => ApplySize();
        _actualSize.Unchecked += (_, _) => ApplySize();
        _exhibit.Click += async (_, _) => await ToggleExhibitAsync();
        _ctl.PropertyChanged += OnControllerChanged;
        _timer.Tick += (_, _) => Flush();
        _timer.Start();
        _answerTimer.Tick += (_, _) =>
        {
            _answerTimer.Stop();
            if (Controlling && _status.Visibility != Visibility.Visible)
                ShowControlInfo(L.T("لم يرد حاسوب التلميذ على طلب التحكم") +
                                (string.IsNullOrEmpty(_item.Version) ? "" : L.T(" (برنامج التلميذ {0})", _item.Version)) +
                                L.T(": حدّث برنامج التلميذ"), warning: true);
        };
        UpdateTitle();
    }

    bool Controlling => _control.IsChecked == true;

    /// <summary>The big pointer follows the mouse: always when only watching, by choice when controlling.</summary>
    bool ShowsPointer => !Controlling || _bigPointer.IsChecked == true;

    public StudentItem Item => _item;

    /// <summary>Switch to another PC (double-click on another tile); <paramref name="control"/>: take control at once.</summary>
    public void Watch(StudentItem item, ImageSource? bitmap, bool control = false)
    {
        if (Controlling) _control.IsChecked = false;
        _item = item;
        _image.Source = bitmap;
        ApplySize();
        _status.Text = L.T("جارٍ الاتصال بحاسوب التلميذ...");
        _status.Visibility = Visibility.Visible;
        UpdateTitle();
        ShowExhibit();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (control) _control.IsChecked = true; // the student keeps the request until its stream is up
    }

    async Task ToggleExhibitAsync()
    {
        _exhibit.IsEnabled = false;
        string? error = null;
        if (_ctl.Exhibited == _item) await _ctl.StopShareAsync();
        else if (!_ctl.IsSharing || _ctl.Exhibited is not null
                 || Dialogs.Confirm(L.T("شاشتك معروضة الآن على التلاميذ. هل تريد إيقافها وعرض شاشة هذا التلميذ بدلاً منها؟")))
            error = await _ctl.ExhibitAsync(_item);
        _exhibit.IsEnabled = true;
        ShowExhibit();
        if (error is not null) Dialogs.Warn(error);
    }

    void OnControllerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TeacherController.Exhibited)) ShowExhibit();
    }

    void ShowExhibit()
    {
        bool on = _ctl.Exhibited == _item;
        _exhibit.IsChecked = on;
        _exhibit.Content = on ? L.T("إيقاف العرض على الآخرين") : L.T("عرض على الآخرين");
        _exhibit.Background = on ? new SolidColorBrush(Color.FromRgb(0xE8, 0x74, 0x3B)) : null;
        _exhibit.Foreground = on ? Brushes.White : null;
    }

    public void OnFirstFrame()
    {
        _status.Visibility = Visibility.Collapsed;
        // "Control" may have been pressed before the student's stream was up: say it again now it surely listens.
        if (Controlling) RequestControl(true);
    }

    /// <summary>The student's answer to "Control", or a later complaint that its Windows ignores the input.</summary>
    public void OnControlAnswer(bool ok, string? message)
    {
        _answerTimer.Stop();
        if (!Controlling) return;
        // "admin": the student program runs as administrator, so programs run as administrator obey too.
        if (ok && message == "limited")
            ShowControlInfo(L.T("التحكم فعّال، لكن ليس في برامج المسؤول (حساب التلميذ ليس حساب مسؤول)"), warning: true);
        else if (ok) ShowControlInfo(L.T("التحكم فعّال"), warning: false);
        else ShowControlInfo(message ?? L.T("رفض حاسوب التلميذ التحكم"), warning: true);
    }

    void ShowControlInfo(string? text, bool warning)
    {
        _controlInfo.Text = text ?? "";
        _controlInfo.Foreground = warning ? new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x4F)) : Brushes.White;
    }

    void RequestControl(bool on)
    {
        _ctl.SendInput(_item, new InputPayload { Kind = InputKind.Control, On = on });
        if (on) _answerTimer.Start();
        else _answerTimer.Stop();
    }

    /// <summary>Fitted to the window, or pixel for pixel on this screen (whatever the Windows text size).</summary>
    void ApplySize()
    {
        bool actual = _actualSize.IsChecked == true && _image.Source is BitmapSource;
        var bars = actual ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        _scroll.HorizontalScrollBarVisibility = bars;
        _scroll.VerticalScrollBarVisibility = bars;
        if (actual && _image.Source is BitmapSource b)
        {
            var toDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            _image.Stretch = Stretch.Fill;
            _image.Width = b.PixelWidth / toDevice.M11;
            _image.Height = b.PixelHeight / toDevice.M22;
        }
        else
        {
            _image.Stretch = Stretch.Uniform;
            _image.Width = _image.Height = double.NaN;
        }
    }

    public void OnEnded(string message)
    {
        if (Controlling) _control.IsChecked = false;
        _status.Text = message;
        _status.Visibility = Visibility.Visible;
    }

    void UpdateTitle()
    {
        Title = L.T("شاشة ") + _item.DisplayName;
        _title.Text = Title;
    }

    static Button BarButton(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(4, 0, 4, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    void ToggleFullScreen()
    {
        if (WindowStyle == WindowStyle.None)
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _stateBeforeFull;
            return;
        }
        _stateBeforeFull = WindowState;
        WindowStyle = WindowStyle.None;
        WindowState = WindowState.Normal; // a maximized window only covers the screen after a state change
        WindowState = WindowState.Maximized;
    }

    // ---------------------------------------------------------------- mouse

    Point Normalize(Point p) => new(
        _image.ActualWidth > 0 ? Math.Max(0, Math.Min(1, p.X / _image.ActualWidth)) : 0,
        _image.ActualHeight > 0 ? Math.Max(0, Math.Min(1, p.Y / _image.ActualHeight)) : 0);

    void OnMove(Point p)
    {
        _inside = true;
        _pendingMove = Normalize(p);
    }

    void OnLeave()
    {
        _inside = false;
        _pendingMove = null;
        if (ShowsPointer) _ctl.SendPointer(_item, new PointerPayload { Visible = false });
    }

    /// <summary>Throttled: at most 20 pointer updates (30 moves when controlling) a second, only when the mouse moved.</summary>
    void Flush()
    {
        if (_pendingMove is not { } p) return;
        _pendingMove = null;
        _last = p;
        if (Controlling) _ctl.SendInput(_item, new InputPayload { Kind = InputKind.Move, X = p.X, Y = p.Y });
        if (ShowsPointer) _ctl.SendPointer(_item, new PointerPayload { X = p.X, Y = p.Y, Button = _button });
    }

    static string? ButtonName(MouseButton b) => b switch
    {
        MouseButton.Left => PointerButton.Left,
        MouseButton.Right => PointerButton.Right,
        MouseButton.Middle => "middle",
        _ => null,
    };

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        var name = ButtonName(e.ChangedButton);
        if (name is null) return;
        e.Handled = true;
        _image.CaptureMouse();
        var p = Normalize(e.GetPosition(_image));
        _pendingMove = null;
        _last = p;
        if (Controlling) _ctl.SendInput(_item, new InputPayload { Kind = InputKind.Down, X = p.X, Y = p.Y, Button = name });
        if (name == "middle" || !ShowsPointer) return;
        _button = name;
        _ctl.SendPointer(_item, new PointerPayload { X = p.X, Y = p.Y, Button = _button });
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        var name = ButtonName(e.ChangedButton);
        if (name is null) return;
        e.Handled = true; // no context menu on right-click
        _image.ReleaseMouseCapture();
        var p = Normalize(e.GetPosition(_image));
        if (Controlling) _ctl.SendInput(_item, new InputPayload { Kind = InputKind.Up, X = p.X, Y = p.Y, Button = name });
        _button = PointerButton.None;
        if (!ShowsPointer) return;
        _ctl.SendPointer(_item, new PointerPayload { X = p.X, Y = p.Y, Button = _button, Visible = _inside });
    }

    // ---------------------------------------------------------------- remote control

    void SetBigPointer(bool on)
    {
        _ctl.Settings.PointerWhileControlling = on;
        _ctl.Settings.Save();
        if (!Controlling) return;
        if (on && _inside) _pendingMove = _last; // shows at once where the mouse is
        else if (!on) _ctl.SendPointer(_item, new PointerPayload { Visible = false });
    }

    void SetControl(bool on)
    {
        _button = PointerButton.None;
        RequestControl(on);
        ShowControlInfo(on ? L.T("جارٍ طلب التحكم...") : null, warning: false);
        _control.Background = on ? new SolidColorBrush(Color.FromRgb(0xE5, 0x23, 0x23)) : null;
        _control.Foreground = on ? Brushes.White : null;
        _control.Content = on ? L.T("إيقاف التحكم") : L.T("التحكم بالحاسوب");
        _ctl.Activity = on ? L.T("تتحكم الآن في {0}", _item.DisplayName) : L.T("انتهى التحكم في {0}", _item.DisplayName);
        if (on) _image.Focus();
    }

    /// <summary>Keys go by scan code, so the student's own keyboard layout decides the character.</summary>
    void OnKey(KeyEventArgs e, bool up)
    {
        if (!Controlling) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;
        int scan = (int)MapVirtualKey((uint)vk, 0 /* MAPVK_VK_TO_VSC */);
        if (scan == 0) return;
        e.Handled = true; // Alt+F4, Tab, arrows... act on the student's PC, not here
        _ctl.SendInput(_item, new InputPayload { Kind = InputKind.Key, ScanCode = scan, Extended = IsExtended(key), KeyUp = up });
    }

    static bool IsExtended(Key k) => k is Key.Right or Key.Left or Key.Up or Key.Down or Key.Insert or Key.Delete
        or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.RightCtrl or Key.RightAlt or Key.Divide
        or Key.NumLock or Key.LWin or Key.RWin or Key.Apps or Key.PrintScreen;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Controlling) _control.IsChecked = false;
        _timer.Stop();
        _answerTimer.Stop();
        _ctl.PropertyChanged -= OnControllerChanged;
        base.OnClosing(e);
    }

    [DllImport("user32.dll")]
    static extern uint MapVirtualKey(uint code, uint mapType);
}
