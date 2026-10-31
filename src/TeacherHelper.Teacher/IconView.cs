using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace TeacherHelper.Teacher;

/// <summary>
/// Line icon drawn from a 24×24 path (see Icons in App.xaml). Replaces the Segoe MDL2 Assets icon font,
/// which does not exist on Windows 7 / 8. Never mirrored by the right-to-left layout.
/// </summary>
public sealed class IconView : Viewbox
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(IconView),
            new PropertyMetadata(null, (d, e) => ((IconView)d)._path.Data = (Geometry)e.NewValue));

    public static readonly DependencyProperty BrushProperty =
        DependencyProperty.Register(nameof(Brush), typeof(Brush), typeof(IconView),
            new PropertyMetadata(Brushes.White, (d, e) => ((IconView)d)._path.Stroke = (Brush)e.NewValue));

    readonly Path _path = new()
    {
        Stroke = Brushes.White,
        StrokeThickness = 1.6,
        StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
    };

    public IconView()
    {
        FlowDirection = FlowDirection.LeftToRight;
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(_path);
        Child = canvas;
    }

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public Brush Brush
    {
        get => (Brush)GetValue(BrushProperty);
        set => SetValue(BrushProperty, value);
    }
}
