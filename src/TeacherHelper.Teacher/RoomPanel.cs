using TeacherHelper.Shared;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TeacherHelper.Teacher;

/// <summary>
/// The room plan: each tile where the teacher dragged its PC (<see cref="StudentItem.RoomX"/>, in tiles, any sign),
/// every tile as large as the plan allows in the visible area. PCs never placed wait in a strip under the plan
/// (sorted by name); while the teacher moves PCs the plan has one free tile on every side to grow into, and the strip
/// is always there to drop a PC back into.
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
    /// <summary>The strip's title row, in tiles.</summary>
    const double StripTitle = 0.5;

    public static readonly DependencyProperty EditingProperty = DependencyProperty.Register(
        nameof(Editing), typeof(bool), typeof(RoomPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The teacher is moving PCs: the grid, the free border and the strip are shown.</summary>
    public bool Editing { get => (bool)GetValue(EditingProperty); set => SetValue(EditingProperty, value); }

    // The plan's frame, in plan coordinates (tiles): its top-left corner, its size, where the strip starts (its title
    // row; NaN: no strip) and how many PCs per strip row. Kept while a tile is dragged.
    double _originX, _originY, _cols = 1, _rows = 1, _planRows, _stripTop = double.NaN;
    int _stripCols = 1;

    public double CellWidth { get; private set; } = 120;
    public double CellHeight { get; private set; } = 90;

    /// <summary>While a tile is dragged the plan keeps its frame (it would jump under the mouse otherwise).</summary>
    public bool Frozen { get; set; }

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

    /// <summary>The PCs never placed, in name order.</summary>
    List<UIElement> Loose() => InternalChildren.Cast<UIElement>()
        .Where(c => ItemOf(c) is not { RoomX: not null, RoomY: not null })
        .OrderBy(c => ItemOf(c)?.PcLabel ?? "", NaturalComparer.Instance)
        .ToList();

    /// <summary>Where each child goes, in plan coordinates: its place, or its cell in the strip.</summary>
    List<Placed> Positions()
    {
        var list = new List<Placed>();
        foreach (UIElement child in InternalChildren)
            if (ItemOf(child) is { RoomX: { } x, RoomY: { } y }) list.Add(new Placed(child, x, y));
        var loose = Loose();
        double top = _originY + (double.IsNaN(_stripTop) ? _planRows : _stripTop) + StripTitle;
        for (int i = 0; i < loose.Count; i++)
            list.Add(new Placed(loose[i], _originX + i % _stripCols, top + i / _stripCols));
        return list;
    }

    /// <summary>Where a PC is on the plan now (in the strip for one not placed).</summary>
    public Point? PlaceOf(StudentItem item)
    {
        var p = Positions().FirstOrDefault(p => ItemOf(p.Child) == item);
        return p is null ? null : new Point(p.X, p.Y);
    }

    /// <summary>A point of the plan (plan coordinates) is in the strip: a PC dropped there loses its place.</summary>
    public bool InStrip(double y) => !double.IsNaN(_stripTop) && y >= _originY + _stripTop;

    /// <summary>The cells a dragged tile may go to (the frame shown).</summary>
    public Rect Bounds => new(_originX, _originY, Math.Max(0, _cols - 1), Math.Max(0, _rows - 1));

    void ComputeFrame()
    {
        var placed = InternalChildren.Cast<UIElement>().Select(ItemOf)
            .Where(i => i is { RoomX: not null, RoomY: not null }).Select(i => new Point(i!.RoomX!.Value, i.RoomY!.Value)).ToList();
        int loose = InternalChildren.Count - placed.Count;
        double margin = Editing ? 1 : 0;

        double minX = 0, minY = 0, maxX = 0, maxY = 0;
        if (placed.Count > 0)
        {
            minX = Math.Floor(placed.Min(p => p.X));
            minY = Math.Floor(placed.Min(p => p.Y));
            maxX = Math.Ceiling(placed.Max(p => p.X)) + 1;
            maxY = Math.Ceiling(placed.Max(p => p.Y)) + 1;
        }
        _originX = minX - margin;
        _originY = minY - margin;
        double planCols = maxX + margin - _originX;
        _planRows = maxY + margin - _originY;
        // Nothing placed yet while moving: a free area of two rows above the strip to drop the first PCs into.
        if (Editing && placed.Count == 0) _planRows = 2;

        bool strip = loose > 0 || Editing;
        _stripCols = Math.Max(1, (int)Math.Max(planCols, Math.Ceiling(Math.Sqrt(loose * 1.8))));
        int stripRows = Math.Max(Editing ? 1 : 0, (loose + _stripCols - 1) / _stripCols);
        _stripTop = strip ? _planRows : double.NaN;
        _cols = Math.Max(1, Math.Max(planCols, strip ? _stripCols : 0));
        _rows = Math.Max(1, _planRows + (strip ? StripTitle + stripRows : 0));
    }

    protected override Size MeasureOverride(Size available)
    {
        if (!Frozen) ComputeFrame();

        // Scroll bars are off in plan view: the visible area is what we get (infinite only in odd hosts).
        double w = double.IsInfinity(available.Width) ? 1200 : available.Width;
        // Room under the last row for the second name of a PC shared by two students (drawn under its tile).
        double h = (double.IsInfinity(available.Height) ? 700 : available.Height) - SecondNameHeight;
        if (!Frozen)
        {
            // As wide as the area allows; as tall as the picture needs (screen proportions) or as the rows allow. A
            // plan with many rows gets wider-than-tall tiles: the names stay readable, the picture shows on hover.
            double width = Math.Max(MinCell, Math.Min(MaxCell, w / _cols));
            CellHeight = Math.Max(MinCellHeight, Math.Min((width - Gap) * 0.6 + NameHeight + Gap, h / _rows));
            double picture = CellHeight - Gap - NameHeight;
            CellWidth = Math.Max(MinCell, Math.Min(width, picture / 0.6 * 1.6 + Gap));
        }

        var tile = new Size(CellWidth - Gap, CellHeight - Gap);
        foreach (UIElement child in InternalChildren) child.Measure(tile);
        return new Size(Math.Min(w, _cols * CellWidth), Math.Min(h, _rows * CellHeight));
    }

    double _offsetX;

    protected override Size ArrangeOverride(Size final)
    {
        // Centred in the visible area.
        _offsetX = Math.Max(0, (final.Width - _cols * CellWidth) / 2);
        foreach (var p in Positions())
            p.Child.Arrange(new Rect(ToScreenX(p.X) + Gap / 2, ToScreenY(p.Y) + Gap / 2, CellWidth - Gap, CellHeight - Gap));
        return final;
    }

    double ToScreenX(double x) => _offsetX + (x - _originX) * CellWidth;
    double ToScreenY(double y) => (y - _originY) * CellHeight;

    /// <summary>Plan coordinates (tiles) of a point of this panel.</summary>
    public Point ToPlace(Point p) => new((p.X - _offsetX) / CellWidth + _originX, p.Y / CellHeight + _originY);

    protected override void OnVisualChildrenChanged(DependencyObject? added, DependencyObject? removed)
    {
        base.OnVisualChildrenChanged(added, removed);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the empty area takes the clicks too
        double left = _offsetX, right = _offsetX + _cols * CellWidth;
        double planBottom = Editing || !double.IsNaN(_stripTop) ? _planRows * CellHeight : RenderSize.Height;

        if (Editing)
        {
            var grid = new Pen(new SolidColorBrush(Color.FromRgb(0xE2, 0xE6, 0xEC)), 1);
            for (double x = 0; x <= _cols; x++)
                dc.DrawLine(grid, new Point(left + x * CellWidth, 0), new Point(left + x * CellWidth, planBottom));
            for (double y = 0; y <= _planRows; y++)
                dc.DrawLine(grid, new Point(left, y * CellHeight), new Point(right, y * CellHeight));
        }

        if (double.IsNaN(_stripTop)) return;
        double top = _stripTop * CellHeight;
        var band = new Rect(new Point(Math.Max(0, left - 4), top), new Point(Math.Min(RenderSize.Width, right + 4), Math.Max(top, Math.Min(RenderSize.Height, _rows * CellHeight + 4))));
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x50, 0xE8, 0xEC, 0xF2)),
            new Pen(new SolidColorBrush(Color.FromRgb(0xB0, 0xB8, 0xC4)), 1) { DashStyle = DashStyles.Dash }, band, 6, 6);
        var title = Editing
            ? L.T("حواسيب لم توضع في المخطط: اسحب كل حاسوب إلى مكانه في الأعلى (واسحب حاسوبا إلى هنا لإزالته من المخطط)")
            : L.T("حواسيب لم توضع في المخطط بعد: اضغط «تحريك الحواسيب» ثم اسحب كل حاسوب إلى مكانه");
#pragma warning disable CS0618 // net45: no DPI-aware constructor
        var text = new FormattedText(title, CultureInfo.CurrentUICulture, L.FlowOf(title),
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 12,
            new SolidColorBrush(Color.FromRgb(0x6B, 0x75, 0x82)))
        {
            MaxTextWidth = Math.Max(10, band.Width - 16),
            MaxTextHeight = Math.Max(12, StripTitle * CellHeight),
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Left, // = the right edge in right-to-left
        };
#pragma warning restore CS0618
        dc.DrawText(text, new Point(band.Left + 8, top + Math.Max(2, (StripTitle * CellHeight - text.Height) / 2)));
    }
}
