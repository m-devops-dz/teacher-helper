using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// The teacher's mouse pointer while their screen is shown, drawn by this PC above the video (the video itself has
/// no pointer, see <see cref="SharePayload.SeparateCursor"/>). Positions arrive up to 30 times a second; between two
/// of them the pointer glides at the screen's own refresh rate, so it moves smoothly even on a slow video.
/// Transparent and click-through, like <see cref="PointerOverlay"/>.
/// </summary>
sealed class ShareCursorOverlay : Window
{
    /// <summary>Longest glide between two positions; longer gaps (pauses) are not stretched.</summary>
    const double MaxGlideMs = 60;
    /// <summary>A jump of more than this part of the screen is shown at once, not glided.</summary>
    const double SnapDistance = 0.25;

    readonly Dictionary<string, Shape> _shapes = new();
    readonly Canvas _canvas = new();
    readonly Image _image = new() { Visibility = Visibility.Collapsed };

    /// <summary>The teacher is clicking: a mouse with the pressed button in red, as in remote control.</summary>
    readonly Canvas _mouse;
    const double ClickScale = 0.4; // the 60 x 90 remote-control mouse, 24 x 36 here
    readonly System.Windows.Shapes.Path _leftButton, _rightButton;
    string _button = PointerButton.None;
    int _teacherWidth = 1920, _teacherHeight = 1080;
    Shape? _shape;
    Point _from, _to, _now;
    DateTime _glideStart, _lastUpdate;
    double _glideMs;
    bool _gliding;

    sealed class Shape
    {
        public Shape(BitmapSource bitmap, int hotX, int hotY)
        {
            Bitmap = bitmap;
            HotX = hotX;
            HotY = hotY;
        }

        public BitmapSource Bitmap { get; }
        public int HotX { get; }
        public int HotY { get; }
    }

    /// <param name="topmost">
    /// False for the replay: the overlay is then owned by the player's window (above it, but not above other programs)
    /// and placed on it with <see cref="SetArea"/>.
    /// </param>
    public ShareCursorOverlay(bool topmost = true)
    {
        Title = AppInfo.Name;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = topmost;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        // The primary screen in WPF units (this program is DPI aware): ffplay shows the video there, full screen.
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;

        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _canvas.Children.Add(_image);
        _mouse = PointerOverlay.MouseGlyph(out _leftButton, out _rightButton);
        _mouse.Visibility = Visibility.Collapsed;
        // Small and see-through, beside the pointer: it tells which button, without hiding what is pointed at.
        _mouse.RenderTransform = new ScaleTransform(ClickScale, ClickScale);
        _mouse.Opacity = 0.85;
        _canvas.Children.Add(_mouse);
        Content = _canvas;

        SizeChanged += (_, _) => Place();
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.AddExStyle(h, Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            try { Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE); } catch { }
        };
    }

    /// <summary>Starts a share: the teacher's screen size tells how the video is fitted on this screen.</summary>
    public void Begin(int teacherWidth, int teacherHeight)
    {
        if (teacherWidth > 0 && teacherHeight > 0)
        {
            _teacherWidth = teacherWidth;
            _teacherHeight = teacherHeight;
        }
        _image.Visibility = Visibility.Collapsed;
        _mouse.Visibility = Visibility.Collapsed;
        _shape = null;
        if (!IsVisible) Show();
        Raise();
        CompositionTarget.Rendering -= OnRendering;
        CompositionTarget.Rendering += OnRendering;
    }

    public void End()
    {
        CompositionTarget.Rendering -= OnRendering;
        _image.Visibility = Visibility.Collapsed;
        _mouse.Visibility = Visibility.Collapsed;
        if (IsVisible) Hide();
    }

    /// <summary>Above the video player, which is made topmost again every second.</summary>
    public void Raise()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero || !IsVisible || !Topmost) return;
        Native.SetWindowPos(h, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    /// <summary>The video's place on the screen, in WPF units (the replay window's client area).</summary>
    public void SetArea(Rect area)
    {
        if (Left != area.Left) Left = area.Left;
        if (Top != area.Top) Top = area.Top;
        if (Width != area.Width) Width = area.Width;
        if (Height != area.Height) Height = area.Height;
    }

    public void AddShape(CursorShapePayload p)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = new MemoryStream(Convert.FromBase64String(p.Png));
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            _shapes[p.Id] = new Shape(bitmap, p.HotX, p.HotY);
        }
        catch (Exception ex)
        {
            Log.Error("Bad pointer shape from the teacher", ex);
        }
    }

    public void Update(ShareCursorPayload p)
    {
        var now = DateTime.UtcNow;
        double sinceLast = (now - _lastUpdate).TotalMilliseconds;
        _lastUpdate = now;

        if (!p.Visible || !_shapes.TryGetValue(p.Shape, out var shape))
        {
            _image.Visibility = Visibility.Collapsed;
            _mouse.Visibility = Visibility.Collapsed;
            _gliding = false;
            return;
        }
        if (!ReferenceEquals(shape, _shape))
        {
            _shape = shape;
            _image.Source = shape.Bitmap;
        }

        var target = new Point(Clamp(p.X), Clamp(p.Y));
        bool wasHidden = _image.Visibility != Visibility.Visible;
        if (wasHidden || Math.Abs(target.X - _now.X) > SnapDistance || Math.Abs(target.Y - _now.Y) > SnapDistance)
        {
            _now = _to = target;
            _gliding = false;
        }
        else
        {
            // Glide from where the pointer is drawn now to the new position, over about the time between two updates.
            _from = _now;
            _to = target;
            _glideStart = now;
            _glideMs = Math.Max(15, Math.Min(MaxGlideMs, sinceLast));
            _gliding = true;
        }
        _button = p.Button ?? PointerButton.None;
        bool pressed = _button is PointerButton.Left or PointerButton.Right;
        if (pressed)
        {
            _leftButton.Fill = _button == PointerButton.Left ? PointerOverlay.Red : Brushes.White;
            _rightButton.Fill = _button == PointerButton.Right ? PointerOverlay.Red : Brushes.White;
        }
        Place();
        _image.Visibility = Visibility.Visible;
        _mouse.Visibility = pressed ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnRendering(object? sender, EventArgs e)
    {
        if (!_gliding) return;
        double f = (DateTime.UtcNow - _glideStart).TotalMilliseconds / _glideMs;
        if (f >= 1)
        {
            f = 1;
            _gliding = false;
        }
        _now = new Point(_from.X + (_to.X - _from.X) * f, _from.Y + (_to.Y - _from.Y) * f);
        Place();
    }

    /// <summary>ffplay fits the video to the screen keeping its proportions (black bars if they differ).</summary>
    void Place()
    {
        if (_shape is null) return;
        double scale = Math.Min(ActualWidth / _teacherWidth, ActualHeight / _teacherHeight);
        if (scale <= 0 || double.IsNaN(scale)) return;
        double videoWidth = _teacherWidth * scale, videoHeight = _teacherHeight * scale;
        double left = (ActualWidth - videoWidth) / 2, top = (ActualHeight - videoHeight) / 2;

        // The bitmap is in the teacher's pixels: scaled like the video, so it looks as it did inside the picture.
        // Never below 3/4 of this screen's own pixels, so it stays easy to see on a small screen.
        double size = Math.Max(scale, 0.75 * DipPerPixel);
        _image.Width = _shape.Bitmap.PixelWidth * size;
        _image.Height = _shape.Bitmap.PixelHeight * size;
        double x = left + _now.X * videoWidth, y = top + _now.Y * videoHeight;
        Canvas.SetLeft(_image, x - _shape.HotX * size);
        Canvas.SetTop(_image, y - _shape.HotY * size);
        // To the right of the pointer picture (to its left near the right edge), a little below the tip.
        double mouseWidth = 60 * ClickScale, gap = 4;
        double right = x - _shape.HotX * size + _image.Width * 0.6 + gap; // pointer pictures are mostly empty on the right
        Canvas.SetLeft(_mouse, right + mouseWidth <= ActualWidth ? right : x - _shape.HotX * size - gap - mouseWidth);
        Canvas.SetTop(_mouse, y + 6);
    }

    /// <summary>WPF units per pixel of this screen (1 at 100 %).</summary>
    double DipPerPixel => PresentationSource.FromVisual(this)?.CompositionTarget is { } t ? 1 / t.TransformToDevice.M11 : 1;

    static double Clamp(double v) => Math.Max(0, Math.Min(1, v));
}
