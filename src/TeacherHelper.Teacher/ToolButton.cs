using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TeacherHelper.Teacher;

/// <summary>Toolbar button: big coloured line icon above a caption, like NetSupport's ribbon.</summary>
public sealed class ToolButton : Button
{
    public static readonly DependencyProperty IconProperty =
        DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(ToolButton), new PropertyMetadata(null));

    public static readonly DependencyProperty GlyphBrushProperty =
        DependencyProperty.Register(nameof(GlyphBrush), typeof(Brush), typeof(ToolButton),
            new PropertyMetadata(new SolidColorBrush(Color.FromRgb(0x3A, 0xA0, 0xD8))));

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public Brush GlyphBrush
    {
        get => (Brush)GetValue(GlyphBrushProperty);
        set => SetValue(GlyphBrushProperty, value);
    }
}
