using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TeacherHelper.Teacher;

/// <summary>Toolbar button: big coloured glyph (Segoe MDL2 Assets) above a caption, like NetSupport's ribbon.</summary>
public sealed class ToolButton : Button
{
    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(ToolButton), new PropertyMetadata(""));

    public static readonly DependencyProperty GlyphBrushProperty =
        DependencyProperty.Register(nameof(GlyphBrush), typeof(Brush), typeof(ToolButton),
            new PropertyMetadata(new SolidColorBrush(Color.FromRgb(0x3A, 0xA0, 0xD8))));

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public Brush GlyphBrush
    {
        get => (Brush)GetValue(GlyphBrushProperty);
        set => SetValue(GlyphBrushProperty, value);
    }
}
