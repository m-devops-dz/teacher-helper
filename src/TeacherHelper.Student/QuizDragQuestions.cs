using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using TeacherHelper.Shared;
using Image = System.Windows.Controls.Image;
using Path = System.Windows.Shapes.Path;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace TeacherHelper.Student;

/// <summary>
/// The questions answered by dragging: put items in order, and fill gaps (in a text or on a picture) with word or
/// picture cards. Everything can also be done without dragging: arrows for the order; for the gaps, a click on a card
/// then a click on its gap (a click on a filled gap sends its card back). Weak mice and touch screens are common in
/// the labs.
/// </summary>
sealed partial class QuizWindow
{
    const string DragFormat = "TeacherHelper.QuizCard";
    static readonly Brush DropHover = Frozen(Color.FromRgb(0xFF, 0xF4, 0xD6));
    static readonly Brush GreenSoft = Frozen(Color.FromRgb(0xE6, 0xF6, 0xEC));

    /// <summary>Over a button that stays visible: a light tint only.</summary>
    static readonly Brush SeeThroughHover = Frozen(Color.FromArgb(0x66, 0xFF, 0xD8, 0x6B));

    /// <summary>A drag is running (the window must not be brought to the front meanwhile).</summary>
    bool _dragging;

    /// <summary>The card clicked, waiting for a click on a gap; only for the question <see cref="_pickedFor"/>.</summary>
    string? _picked, _pickedFor;

    /// <summary>A new answer for an order / gaps question: sent to the teacher, then the page is drawn again.</summary>
    void SetAnswer(QuizQuestionPayload q, List<string> value)
    {
        _answers.TryGetValue(q.Id, out var now);
        if (now is null || !now.SequenceEqual(value))
        {
            if (value.Count == 0) _answers.Remove(q.Id);
            else _answers[q.Id] = value;
            Answered?.Invoke(q.Id, new List<string>(value));
        }
        ShowQuestion();
    }

    // ---------------------------------------------------------------- order

    /// <summary>The items as the student has them now (as they arrived, mixed by the teacher, until moved).</summary>
    List<QuizAnswerChoice> CurrentOrder(QuizQuestionPayload q)
    {
        var all = _choiceOrder[q.Id];
        if (!_answers.TryGetValue(q.Id, out var ids)) return all.ToList();
        var list = ids.Select(id => all.FirstOrDefault(a => a.Id == id)).Where(a => a is not null).Select(a => a!).ToList();
        list.AddRange(all.Where(a => !list.Contains(a)));
        return list;
    }

    void MoveItem(QuizQuestionPayload q, string id, int to)
    {
        var items = CurrentOrder(q);
        var item = items.FirstOrDefault(a => a.Id == id);
        if (item is null) return;
        items.Remove(item);
        items.Insert(Math.Max(0, Math.Min(to, items.Count)), item);
        SetAnswer(q, items.Select(a => a.Id).ToList());
    }

    UIElement OrderBody(QuizQuestionPayload q)
    {
        var items = CurrentOrder(q);
        bool answered = _answers.ContainsKey(q.Id);
        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            int at = i;
            var number = new Border
            {
                Width = Math.Max(30, F(38)), Height = Math.Max(30, F(38)), CornerRadius = new CornerRadius(Math.Max(15, F(19))),
                Background = answered ? Accent : AccentSoft, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(), FontSize = F(18), FontWeight = FontWeights.Bold, Foreground = answered ? Brushes.White : Accent,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var up = Arrow(true);
            up.IsEnabled = i > 0;
            up.Click += (_, _) => MoveItem(q, item.Id, at - 1);
            var down = Arrow(false);
            down.IsEnabled = i < items.Count - 1;
            down.Click += (_, _) => MoveItem(q, item.Id, at + 1);
            var arrows = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { up, down } };

            var row = new DockPanel();
            row.Children.Add(Docked(Grip(), Dock.Left));
            row.Children.Add(Docked(number, Dock.Left));
            row.Children.Add(Docked(arrows, Dock.Right));
            row.Children.Add(CardContent(item, F(110), F(21)));
            var card = new Border
            {
                Background = Brushes.White, BorderBrush = Line, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 5, 0, 5), Cursor = Cursors.SizeAll, Child = row,
            };
            Draggable(card, "item:" + item.Id, null);
            DropTarget(card, on =>
            {
                card.Background = on ? DropHover : Brushes.White;
                card.BorderBrush = on ? Current : Line;
            }, data =>
            {
                if (data.StartsWith("item:", StringComparison.Ordinal)) MoveItem(q, data.Substring(5), at);
            });
            list.Children.Add(card);
        }
        if (!answered)
        {
            var keep = Secondary(L.T("هذا هو ترتيبي"));
            keep.Margin = new Thickness(0, 12, 0, 0);
            keep.Click += (_, _) => SetAnswer(q, items.Select(a => a.Id).ToList());
            list.Children.Add(keep);
        }
        else
        {
            list.Children.Add(new TextBlock
            {
                Text = L.T("✓ تم حفظ ترتيبك. يمكنك تغييره ما دام الاختبار مفتوحاً."), FontSize = F(15), Foreground = Green,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0),
            });
        }
        return list;
    }

    /// <summary>Six dots: "this can be dragged".</summary>
    UIElement Grip() => new Path
    {
        Data = Geometry.Parse("M0,0h4v4h-4z M8,0h4v4h-4z M0,8h4v4h-4z M8,8h4v4h-4z M0,16h4v4h-4z M8,16h4v4h-4z"),
        Fill = Muted, Width = 12, Height = 20, Stretch = Stretch.Uniform, Opacity = 0.6, Margin = new Thickness(0, 0, 14, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    Button Arrow(bool up)
    {
        var b = Flat(new Path
        {
            Data = Geometry.Parse(up ? "M0,10 L8,0 L16,10 Z" : "M0,0 L8,10 L16,0 Z"), Fill = Accent, Width = 16, Height = 10, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        }, Brushes.White, Line, 1.5, 10, new Thickness(0));
        b.Width = Math.Max(38, F(44));
        b.Height = Math.Max(38, F(44));
        b.Margin = new Thickness(4, 0, 0, 0);
        b.ToolTip = up ? L.T("للأعلى") : L.T("للأسفل");
        return b;
    }

    // ---------------------------------------------------------------- gaps

    /// <summary>Gap number → the card in it.</summary>
    Dictionary<int, string> GapMap(QuizQuestionPayload q)
    {
        var map = new Dictionary<int, string>();
        if (_answers.TryGetValue(q.Id, out var entries))
            foreach (var e in entries)
                if (QuizKinds.TryParseGap(e, out int gap, out var id) && !map.ContainsKey(gap)) map[gap] = id;
        return map;
    }

    /// <summary>A card into a gap (0: back to the cards). A card already in the gap goes where the new one came from.</summary>
    void PlaceCard(QuizQuestionPayload q, string cardId, int toGap)
    {
        _picked = null;
        var map = GapMap(q);
        int from = map.Where(kv => kv.Value == cardId).Select(kv => kv.Key).FirstOrDefault();
        if (toGap == 0)
        {
            if (from != 0) map.Remove(from);
        }
        else if (from != toGap)
        {
            map.TryGetValue(toGap, out var there);
            map[toGap] = cardId;
            if (from != 0)
            {
                if (there is not null) map[from] = there;
                else map.Remove(from);
            }
        }
        SetAnswer(q, map.OrderBy(kv => kv.Key).Select(kv => QuizKinds.GapAnswer(kv.Key, kv.Value)).ToList());
    }

    /// <summary>A card dragged from the cards ("card:id") or from a gap ("gap:n:id").</summary>
    static string? DraggedCard(string data) =>
        data.StartsWith("card:", StringComparison.Ordinal) ? data.Substring(5)
        : data.StartsWith("gap:", StringComparison.Ordinal) && data.IndexOf(':', 4) is int c and > 4 ? data.Substring(c + 1)
        : null;

    UIElement GapsBody(QuizQuestionPayload q)
    {
        if (_pickedFor != q.Id) _picked = null;
        var map = GapMap(q);
        var panel = new StackPanel();
        var bank = CardBank(q, map);
        if (q.GapsOnImage)
        {
            if (!string.IsNullOrWhiteSpace(q.Text))
                panel.Children.Add(new TextBlock { Text = q.Text, FontSize = F(26), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 12), LineHeight = F(26) * 1.45 });
            panel.Children.Add(GapPicture(q, map));
            bank.Margin = new Thickness(0, 18, 0, 0);
            panel.Children.Add(bank);
        }
        else
        {
            bank.Margin = new Thickness(0, 14, 0, 0);
            panel.Children.Add(bank);
            // The text with its gaps inside (the gaps wrap with the words, mixed Arabic / Latin text keeps its order).
            var text = new TextBlock { FontSize = F(26), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 12) };
            int last = 0;
            foreach (Match m in QuizKinds.Marker.Matches(q.Text))
            {
                if (m.Index > last) text.Inlines.Add(new Run(q.Text.Substring(last, m.Index - last)));
                var gap = GapBox(q, m.Groups[1].Value[0] - '0', map, null, null);
                gap.Margin = new Thickness(3, 4, 3, 4);
                text.Inlines.Add(new InlineUIContainer(gap) { BaselineAlignment = BaselineAlignment.Center });
                last = m.Index + m.Length;
            }
            if (last < q.Text.Length) text.Inlines.Add(new Run(q.Text.Substring(last)));
            panel.Children.Add(text);
            if (Picture(q.Image, 320) is { } picture) panel.Children.Add(picture);
        }
        return panel;
    }

    /// <summary>The cards not placed yet, with what to do and how many gaps are filled; a card dropped here comes back.</summary>
    Border CardBank(QuizQuestionPayload q, Dictionary<int, string> map)
    {
        var cards = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var card in _choiceOrder[q.Id].Where(c => !map.ContainsValue(c.Id))) cards.Children.Add(CardChip(q, card));
        int gaps = q.GapsOnImage ? q.Gaps.Count : QuizKinds.TextGaps(q.Text).Count;
        var head = new DockPanel { Margin = new Thickness(4, 0, 4, 6) };
        var count = new TextBlock
        {
            Text = L.T("الفراغات المملوءة: {0} من {1}", map.Count, gaps), FontSize = F(15), FontWeight = FontWeights.SemiBold,
            Foreground = map.Count >= gaps ? Green : Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        };
        head.Children.Add(Docked(count, Dock.Right));
        head.Children.Add(new TextBlock
        {
            Text = cards.Children.Count == 0 ? L.T("وضعت كل البطاقات. لإرجاع بطاقة: انقرها في فراغها أو اسحبها إلى هنا.")
                : _picked is not null ? L.T("انقر الآن الفراغ الذي تضع فيه البطاقة المختارة.")
                : map.Count >= gaps ? L.T("ملأت كل الفراغات. البطاقات الباقية زائدة. يمكنك تبديل بطاقة بسحبها إلى فراغ آخر.")
                : q.GapsOnImage && q.GapsKeepPicture ? L.T("البطاقات: اسحب كل بطاقة إلى الزر الذي يناسبها، أو انقر البطاقة ثم انقر الزر.")
                : q.GapsOnImage ? L.T("البطاقات: اسحب كل بطاقة إلى المربع الأبيض الذي يناسبها، أو انقر البطاقة ثم انقر المربع.")
                : L.T("البطاقات: اسحب كل بطاقة إلى فراغها في الجملة، أو انقر البطاقة ثم انقر الفراغ."),
            FontSize = F(15), FontWeight = _picked is not null ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = _picked is not null ? Amber : Muted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        });
        var inside = new StackPanel();
        inside.Children.Add(head);
        inside.Children.Add(cards);
        var bank = new Border
        {
            Background = Tile, BorderBrush = Line, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 10, 12, 10), MinHeight = F(90), Child = inside,
        };
        DropTarget(bank, on => bank.Background = on ? DropHover : Tile, data =>
        {
            if (data.StartsWith("gap:", StringComparison.Ordinal) && DraggedCard(data) is { } id) PlaceCard(q, id, 0);
        });
        return bank;
    }

    /// <summary>
    /// The picture with a white box over each gap (the teacher's picture still shows the button there), or, when the
    /// buttons stay visible, a dashed frame around each and the card as a label under it. Coordinates from the left
    /// whatever the language. A box is at least 34 px, to drop on it easily.
    /// </summary>
    UIElement GapPicture(QuizQuestionPayload q, Dictionary<int, string> map)
    {
        if (Decode(q.Image) is not { } img) return new TextBlock { Text = L.T("(تعذر عرض الصورة)"), Foreground = Muted };
        double maxW = Math.Max(400, Math.Min(1020, _bounds.Width - 220)), maxH = Math.Max(240, _bounds.Height * 0.45);
        double scale = Math.Min(2, Math.Min(maxW / img.PixelWidth, maxH / img.PixelHeight));
        double w = img.PixelWidth * scale, h = img.PixelHeight * scale;
        var canvas = new Canvas { Width = w, Height = h };
        canvas.Children.Add(new Image { Source = img, Width = w, Height = h, Stretch = Stretch.Fill });
        bool keep = q.GapsKeepPicture;
        var tags = new List<UIElement>(); // above all the boxes
        foreach (var g in q.Gaps)
        {
            double bw = Math.Max(34, g.W * w), bh = Math.Max(34, g.H * h);
            var box = GapBox(q, g.Number, map, bw, bh, keep);
            double left = Math.Max(0, Math.Min(w - bw, g.X * w + (g.W * w - bw) / 2));
            double top = Math.Max(0, Math.Min(h - bh, g.Y * h + (g.H * h - bh) / 2));
            Canvas.SetLeft(box, left);
            Canvas.SetTop(box, top);
            canvas.Children.Add(box);
            if (!keep || !map.TryGetValue(g.Number, out var cardId) || _choiceOrder[q.Id].FirstOrDefault(c => c.Id == cardId) is not { } card) continue;

            // The card's label under the button (above it near the bottom), inside the picture
            var tag = GapTag(q, g.Number, card);
            tag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double tw = tag.DesiredSize.Width, th = tag.DesiredSize.Height;
            double tagTop = top + bh + 2 + th <= h ? top + bh + 2 : Math.Max(0, top - th - 2);
            Canvas.SetLeft(tag, Math.Max(0, Math.Min(w - tw, left + (bw - tw) / 2)));
            Canvas.SetTop(tag, tagTop);
            tags.Add(tag);
        }
        foreach (var tag in tags) canvas.Children.Add(tag);
        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 6, 0, 6),
            BorderBrush = Line, BorderThickness = new Thickness(1), Child = canvas,
        };
    }

    /// <summary>A gap: dashed while empty, its card inside once filled. Fixed size on a picture, the card's size in a text.</summary>
    FrameworkElement GapBox(QuizQuestionPayload q, int number, Dictionary<int, string> map, double? width, double? height, bool keep = false)
    {
        map.TryGetValue(number, out var cardId);
        var card = cardId is null ? null : _choiceOrder[q.Id].FirstOrDefault(c => c.Id == cardId);
        bool waiting = _picked is not null; // a card is picked: show where it can go
        // keep: the button under the box stays visible (no fill but a light tint when a card can go there)
        Brush Back(bool on) => keep ? (on || (card is null && waiting) ? SeeThroughHover : Brushes.Transparent)
            : on ? DropHover : card is not null ? GreenSoft : waiting ? DropHover : Brushes.White;
        var frame = new Rectangle
        {
            Fill = Back(false),
            Stroke = card is not null ? Green : waiting ? Current : Accent, StrokeThickness = card is null && waiting ? 3 : 2,
            StrokeDashArray = card is null ? new DoubleCollection { 3, 2 } : null, RadiusX = 6, RadiusY = 6,
        };
        var grid = new Grid { Cursor = Cursors.Hand, Background = Brushes.Transparent };
        if (width is { } bw) grid.Width = bw;
        if (height is { } bh) grid.Height = bh;
        if (width is null)
        {
            grid.MinWidth = F(110);
            grid.MinHeight = F(44);
        }
        grid.Children.Add(frame);
        grid.ToolTip = card is not null ? L.T("انقر لإرجاع البطاقة، أو اسحبها إلى فراغ آخر") : L.T("اسحب بطاقة إلى هنا، أو انقر بطاقة ثم انقر هنا");
        if (card is null && !keep)
        {
            var mark = new TextBlock
            {
                Text = waiting ? L.T("هنا") : number.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = F(16), FontWeight = FontWeights.SemiBold,
                Foreground = waiting ? Amber : Muted, Opacity = waiting ? 1 : 0.6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            grid.Children.Add(height is { } boxHeight
                ? new Viewbox { Child = mark, MaxHeight = Math.Max(12, Math.Min(26, boxHeight - 8)), StretchDirection = StretchDirection.DownOnly }
                : mark);
        }
        if (card is not null && !keep)
        {
            var content = CardContent(card, width is null ? F(44) : 400, F(21));
            grid.Children.Add(width is null
                ? (UIElement)new Border { Padding = new Thickness(10, 4, 10, 4), Child = content, VerticalAlignment = VerticalAlignment.Center }
                : new Viewbox { Margin = new Thickness(3), Child = content });
        }
        Draggable(grid, card is null ? "" : $"gap:{number}:{card.Id}", () =>
        {
            if (_picked is { } picked) PlaceCard(q, picked, number);
            else if (card is not null) PlaceCard(q, card.Id, 0);
        });
        DropTarget(grid, on =>
        {
            frame.Fill = Back(on);
            frame.Stroke = on ? Current : card is not null ? Green : waiting ? Current : Accent;
        }, data =>
        {
            if (DraggedCard(data) is { } id) PlaceCard(q, id, number);
        });
        return grid;
    }

    /// <summary>A card put on a visible button: a label under it, dragged or clicked like the gap itself.</summary>
    Border GapTag(QuizQuestionPayload q, int number, QuizAnswerChoice card)
    {
        var tag = new Border
        {
            Background = GreenSoft, BorderBrush = Green, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2, 8, 3), MaxWidth = 220, Cursor = Cursors.Hand, FlowDirection = L.FlowOf(card.Text),
            Child = CardContent(card, F(30), F(15)),
        };
        Draggable(tag, $"gap:{number}:{card.Id}", () =>
        {
            if (_picked is { } picked) PlaceCard(q, picked, number);
            else PlaceCard(q, card.Id, 0);
        });
        DropTarget(tag, on => tag.Background = on ? DropHover : GreenSoft, data =>
        {
            if (DraggedCard(data) is { } id) PlaceCard(q, id, number);
        });
        return tag;
    }

    Border CardChip(QuizQuestionPayload q, QuizAnswerChoice card)
    {
        bool picked = _picked == card.Id;
        var chip = new Border
        {
            Background = picked ? AmberSoft : Brushes.White, BorderBrush = picked ? Current : Accent, BorderThickness = new Thickness(picked ? 3 : 2),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(6), Cursor = Cursors.Hand,
            Child = CardContent(card, F(56), F(21)),
        };
        Draggable(chip, "card:" + card.Id, () =>
        {
            _picked = picked ? null : card.Id;
            _pickedFor = q.Id;
            ShowQuestion();
        });
        return chip;
    }

    /// <summary>A card's picture and / or word. Small pictures (icons cut from a screenshot) are shown bigger.</summary>
    static UIElement CardContent(QuizAnswerChoice card, double pictureHeight, double fontSize)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (Decode(card.Image) is { } img)
        {
            double height = Math.Min(pictureHeight, Math.Max(36, img.PixelHeight * 1.5));
            panel.Children.Add(new Image
            {
                Source = img, Height = height, MaxWidth = height * 4, Stretch = Stretch.Uniform, FlowDirection = FlowDirection.LeftToRight,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, string.IsNullOrWhiteSpace(card.Text) ? 0 : 10, 0),
            });
        }
        if (!string.IsNullOrWhiteSpace(card.Text))
            panel.Children.Add(new TextBlock { Text = card.Text, FontSize = fontSize, Foreground = Ink, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    // ---------------------------------------------------------------- drag and drop

    /// <summary>Dragged once the mouse moved a little with the button down; a click without moving calls <paramref name="click"/>.</summary>
    void Draggable(UIElement element, string data, Action? click)
    {
        Point? down = null;
        element.PreviewMouseLeftButtonDown += (_, e) => down = e.GetPosition(this);
        element.PreviewMouseMove += (_, e) =>
        {
            if (down is not { } d) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                down = null;
                return;
            }
            var p = e.GetPosition(this);
            if (data.Length == 0 || (Math.Abs(p.X - d.X) < 6 && Math.Abs(p.Y - d.Y) < 6)) return;
            down = null;
            _dragging = true;
            try
            {
                DragDrop.DoDragDrop(element, new DataObject(DragFormat, data), DragDropEffects.Move);
            }
            catch (Exception ex)
            {
                Log.Error("Quiz drag and drop failed", ex);
            }
            finally
            {
                _dragging = false;
            }
        };
        element.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (down is null) return;
            down = null;
            click?.Invoke();
        };
    }

    /// <summary>
    /// Accepts the cards and items of this window. The page is drawn again after the drop, not during it (the
    /// element being dragged would leave the window while the drag is still running).
    /// </summary>
    void DropTarget(FrameworkElement target, Action<bool> highlight, Action<string> dropped)
    {
        target.AllowDrop = true;
        void Over(object sender, DragEventArgs e)
        {
            bool ours = e.Data.GetDataPresent(DragFormat);
            e.Effects = ours ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
            if (ours) highlight(true);
        }
        target.DragEnter += Over;
        target.DragOver += Over;
        target.DragLeave += (_, _) => highlight(false);
        target.Drop += (_, e) =>
        {
            e.Handled = true;
            highlight(false);
            if (e.Data.GetData(DragFormat) is string data)
                Dispatcher.BeginInvoke(new Action(() => dropped(data)));
        };
    }
}
