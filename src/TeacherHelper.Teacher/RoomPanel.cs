using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TeacherHelper.Teacher;

/// <summary>
/// The room plan: each tile at its PC's place (<see cref="StudentItem.RoomX"/>, in tiles), every tile as large as
/// the plan allows in the visible area. Empty places of the room shape are drawn as dashed boxes.
/// </summary>
sealed class RoomPanel : Panel
{
    /// <summary>Height of the name under the picture.</summary>
    const double NameHeight = 18;
    const double Gap = 8;
    const double MinCell = 64;
    const double MaxCell = 320;
    const double MinCellHeight = 46;
    const double SecondNameHeight = 16;

    public static readonly DependencyProperty EditingProperty = DependencyProperty.Register(
        nameof(Editing), typeof(bool), typeof(RoomPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The teacher is moving PCs: the grid of places is shown.</summary>
    public bool Editing { get => (bool)GetValue(EditingProperty); set => SetValue(EditingProperty, value); }

    double _cols = 1, _rows = 1;

    public double CellWidth { get; private set; } = 120;
    public double CellHeight { get; private set; } = 90;

    /// <summary>While a tile is dragged the plan keeps its size (it would jump under the mouse otherwise).</summary>
    public bool Frozen { get; set; }

    RoomLayout? Layout => (DataContext as TeacherController)?.Settings.Room;

    static StudentItem? ItemOf(UIElement child) => (child as FrameworkElement)?.DataContext as StudentItem;

    sealed class Placed
    {
        public Placed(UIElement child, double x, double y)
        {
            Child = child;
            X = x;
            Y = y;
        }

        public UIElement Child { get; }
        public double X { get; }
        public double Y { get; }
    }

    /// <summary>Where a child goes: its place, or (never placed, no room shape yet) the next free cell in rows.</summary>
    List<Placed> Positions()
    {
        var list = new List<Placed>();
        var loose = new List<UIElement>();
        foreach (UIElement child in InternalChildren)
        {
            if (ItemOf(child) is { RoomX: { } x, RoomY: { } y }) list.Add(new Placed(child, x, y));
            else loose.Add(child);
        }
        if (loose.Count > 0)
        {
            double top = list.Count == 0 && (Layout?.Places.Count ?? 0) == 0 ? 0
                : Math.Max(list.Select(p => p.Y).DefaultIfEmpty(-1).Max(), Layout?.Places.Select(p => p.Y).DefaultIfEmpty(-1).Max() ?? -1) + 1.5;
            int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(loose.Count * 1.8)));
            for (int i = 0; i < loose.Count; i++) list.Add(new Placed(loose[i], i % cols, top + i / cols));
        }
        return list;
    }

    protected override Size MeasureOverride(Size available)
    {
        var positions = Positions();
        if (!Frozen)
        {
            var xs = positions.Select(p => p.X).Concat(Layout?.Places.Select(p => p.X) ?? Enumerable.Empty<double>()).ToList();
            var ys = positions.Select(p => p.Y).Concat(Layout?.Places.Select(p => p.Y) ?? Enumerable.Empty<double>()).ToList();
            _cols = xs.Count == 0 ? 1 : xs.Max() + 1;
            _rows = ys.Count == 0 ? 1 : ys.Max() + 1;
        }

        // Scroll bars are off in plan view: the visible area is what we get (infinite only in odd hosts).
        double w = double.IsInfinity(available.Width) ? 1200 : available.Width;
        // Room under the last row for the second name of a PC shared by two students (drawn under its tile).
        double h = (double.IsInfinity(available.Height) ? 700 : available.Height) - SecondNameHeight;
        // As wide as the area allows; as tall as the picture needs (screen proportions) or as the rows allow. A plan
        // with many rows gets wider-than-tall tiles: the names stay readable, the picture shows on hover.
        double width = Math.Max(MinCell, Math.Min(MaxCell, w / _cols));
        CellHeight = Math.Max(MinCellHeight, Math.Min((width - Gap) * 0.6 + NameHeight + Gap, h / _rows));
        double picture = CellHeight - Gap - NameHeight;
        CellWidth = Math.Max(MinCell, Math.Min(width, picture / 0.6 * 1.6 + Gap));

        var tile = new Size(CellWidth - Gap, CellHeight - Gap);
        foreach (UIElement child in InternalChildren) child.Measure(tile);
        return new Size(Math.Min(w, _cols * CellWidth), Math.Min(h, _rows * CellHeight));
    }

    protected override Size ArrangeOverride(Size final)
    {
        // Centred in the visible area.
        double offsetX = Math.Max(0, (final.Width - _cols * CellWidth) / 2);
        foreach (var p in Positions())
            p.Child.Arrange(new Rect(offsetX + p.X * CellWidth + Gap / 2, p.Y * CellHeight + Gap / 2, CellWidth - Gap, CellHeight - Gap));
        _offsetX = offsetX;
        return final;
    }

    protected override void OnVisualChildrenChanged(DependencyObject? added, DependencyObject? removed)
    {
        base.OnVisualChildrenChanged(added, removed);
        InvalidateVisual();
    }

    double _offsetX;

    /// <summary>Plan coordinates (tiles) of a point of this panel.</summary>
    public Point ToPlace(Point p) => new((p.X - _offsetX) / CellWidth, p.Y / CellHeight);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the empty area takes the clicks too
        var layout = Layout;
        var taken = InternalChildren.Cast<UIElement>().Select(ItemOf).Where(i => i?.RoomX is not null).ToList();

        if (Editing)
        {
            var grid = new Pen(new SolidColorBrush(Color.FromRgb(0xE2, 0xE6, 0xEC)), 1);
            for (double x = 0; x <= Math.Max(_cols, 1) + 1; x++)
                dc.DrawLine(grid, new Point(_offsetX + x * CellWidth, 0), new Point(_offsetX + x * CellWidth, RenderSize.Height));
            for (double y = 0; y * CellHeight <= RenderSize.Height; y++)
                dc.DrawLine(grid, new Point(_offsetX, y * CellHeight), new Point(_offsetX + (_cols + 1) * CellWidth, y * CellHeight));
        }

        if (layout is null) return;
        var dash = new Pen(new SolidColorBrush(Color.FromRgb(0xB0, 0xB8, 0xC4)), 1.5) { DashStyle = DashStyles.Dash };
        var fill = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        foreach (var place in layout.Places)
        {
            if (taken.Any(i => Math.Abs(i!.RoomX!.Value - place.X) < 0.5 && Math.Abs(i.RoomY!.Value - place.Y) < 0.5)) continue;
            dc.DrawRoundedRectangle(fill, dash,
                new Rect(_offsetX + place.X * CellWidth + Gap / 2, place.Y * CellHeight + Gap / 2, CellWidth - Gap, CellHeight - Gap), 4, 4);
        }
    }
}
