using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using TeacherHelper.Shared;
using Path = System.Windows.Shapes.Path;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace TeacherHelper.Teacher;

/// <summary>
/// "التقاط من الشاشة": the program steps aside, the screen is frozen in a picture and the teacher drags a rectangle
/// around what they want (a button of Excel or Word, a Scratch block, a part of a window). Works the same on
/// Windows 7 (no snipping tool needed).
/// </summary>
static class ScreenCapture
{
    /// <summary>The part picked, or null (Esc / right click).</summary>
    public static BitmapSource? Pick(Window from)
    {
        // Minimizing the main window hides the quiz editor with it (a dialog of it) without ending that dialog.
        var main = from.Owner ?? from;
        var state = main.WindowState;
        main.WindowState = WindowState.Minimized;
        try
        {
            Wait(TimeSpan.FromMilliseconds(450)); // the minimize animation
            BitmapSource shot;
            try
            {
                shot = Grab();
            }
            catch (Exception ex)
            {
                Log.Error("Screen capture failed", ex);
                return null;
            }
            var picker = new CaptureWindow(shot);
            picker.ShowDialog();
            return picker.Result;
        }
        finally
        {
            main.WindowState = state;
            from.Activate();
        }
    }

    /// <summary>Lets the window manager do its work, without blocking the UI thread.</summary>
    static void Wait(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = time };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>The primary screen, in its real pixels (the program is DPI-aware).</summary>
    static BitmapSource Grab()
    {
        var b = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        using var bmp = new System.Drawing.Bitmap(b.Width, b.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size);
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    sealed class CaptureWindow : Window
    {
        readonly BitmapSource _shot;
        readonly Canvas _canvas = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross };
        readonly Path _shade = new() { Fill = new SolidColorBrush(Color.FromArgb(0x78, 0, 0, 0)), IsHitTestVisible = false };
        readonly Rectangle _frame = new() { Stroke = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)), StrokeThickness = 2, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        readonly TextBlock _size = new() { Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), Padding = new Thickness(6, 2, 6, 2), FontSize = 12, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        Point? _start;

        public CaptureWindow(BitmapSource shot)
        {
            _shot = shot;
            Title = "التقاط من الشاشة";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
            FontFamily = new FontFamily("Segoe UI, Tahoma");

            var help = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1E, 0x5A, 0xA8)), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18, 8, 18, 9), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 24, 0, 0), IsHitTestVisible = false, FlowDirection = FlowDirection.RightToLeft,
                Child = new TextBlock
                {
                    Text = "اسحب بالفأرة حول الجزء المطلوب (زر، أيقونة، جزء من نافذة).    Esc أو الزر الأيمن: إلغاء",
                    Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.SemiBold,
                },
            };
            _shade.Data = new RectangleGeometry(new Rect(0, 0, Width, Height));
            _canvas.Children.Add(_shade);
            _canvas.Children.Add(_frame);
            _canvas.Children.Add(_size);
            Content = new Grid
            {
                Children =
                {
                    new Image { Source = shot, Stretch = Stretch.Fill },
                    _canvas,
                    help,
                },
            };

            _canvas.MouseLeftButtonDown += (_, e) =>
            {
                _start = e.GetPosition(_canvas);
                _canvas.CaptureMouse();
                Update(_start.Value);
            };
            _canvas.MouseMove += (_, e) => { if (_start is not null) Update(e.GetPosition(_canvas)); };
            _canvas.MouseLeftButtonUp += (_, e) =>
            {
                if (_start is not { } start) return;
                _start = null;
                _canvas.ReleaseMouseCapture();
                var r = new Rect(start, e.GetPosition(_canvas));
                if (r.Width < 4 || r.Height < 4)
                {
                    Update(null);
                    return; // a click, not a rectangle: try again
                }
                Result = Cut(r);
                Close();
            };
            MouseRightButtonUp += (_, _) => Close();
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            Loaded += (_, _) => Activate();
        }

        public BitmapSource? Result { get; private set; }

        void Update(Point? to)
        {
            var full = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
            if (_start is not { } start || to is not { } end)
            {
                _shade.Data = full;
                _frame.Visibility = _size.Visibility = Visibility.Collapsed;
                return;
            }
            var r = new Rect(start, end);
            _shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(r));
            Canvas.SetLeft(_frame, r.X - 1);
            Canvas.SetTop(_frame, r.Y - 1);
            _frame.Width = r.Width + 2;
            _frame.Height = r.Height + 2;
            _frame.Visibility = Visibility.Visible;
            var px = ToPixels(r);
            _size.Text = $"{px.Width} × {px.Height}";
            Canvas.SetLeft(_size, r.X);
            Canvas.SetTop(_size, Math.Max(0, r.Y - 24));
            _size.Visibility = Visibility.Visible;
        }

        /// <summary>The window is in device-independent units, the picture in real pixels (DPI scaling).</summary>
        Int32Rect ToPixels(Rect r)
        {
            double sx = _shot.PixelWidth / Math.Max(1, ActualWidth), sy = _shot.PixelHeight / Math.Max(1, ActualHeight);
            int x = Math.Max(0, (int)Math.Round(r.X * sx)), y = Math.Max(0, (int)Math.Round(r.Y * sy));
            int w = Math.Min(_shot.PixelWidth - x, (int)Math.Round(r.Width * sx)), h = Math.Min(_shot.PixelHeight - y, (int)Math.Round(r.Height * sy));
            return new Int32Rect(x, y, Math.Max(1, w), Math.Max(1, h));
        }

        BitmapSource Cut(Rect r)
        {
            var part = new CroppedBitmap(_shot, ToPixels(r));
            part.Freeze();
            return part;
        }
    }
}
