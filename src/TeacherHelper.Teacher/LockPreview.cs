using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// The students' lock screen in small: same layout as LockWindow.xaml of the student program, drawn at the size of a
/// usual classroom screen and scaled down, so the text has its real proportions and wraps where it will there.
/// </summary>
sealed class LockPreview : Border
{
    const double ScreenWidth = 1366, ScreenHeight = 768;

    readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    readonly Border _shade = new() { Background = new SolidColorBrush(Color.FromArgb(0x59, 0, 0, 0)), Visibility = Visibility.Collapsed };
    readonly TextBlock _text = new()
    {
        Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 64, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.85 },
    };

    public LockPreview()
    {
        BorderBrush = Brushes.LightGray;
        BorderThickness = new Thickness(1);
        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(60) };
        var padlock = new Canvas { Width = 24, Height = 24 };
        padlock.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M7,11 V8 A5,5 0 0 1 17,8 V11 M5,11 H19 V21 H5 Z M12,15 V17"), Stroke = Brushes.White, StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });
        center.Children.Add(new Viewbox { Width = 96, Height = 96, Margin = new Thickness(0, 0, 0, 30), Opacity = 0.9, FlowDirection = FlowDirection.LeftToRight, Child = padlock });
        center.Children.Add(_text);
        var screen = new Grid
        {
            Width = ScreenWidth, Height = ScreenHeight, ClipToBounds = true,
            Background = new LinearGradientBrush(Color.FromRgb(0x0F, 0x3D, 0x6E), Color.FromRgb(0x1B, 0x6F, 0xB5), new Point(0, 0), new Point(1, 1)),
        };
        screen.Children.Add(_image);
        screen.Children.Add(_shade);
        screen.Children.Add(center);
        Child = new Viewbox { Stretch = Stretch.Uniform, Child = screen };
    }

    public string Text
    {
        set
        {
            _text.Text = value;
            _text.FlowDirection = L.FlowOf(value);
        }
    }

    public double TextSize { set => _text.FontSize = value > 8 ? value : 64; }

    public ImageSource? Picture
    {
        set
        {
            _image.Source = value;
            _shade.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
