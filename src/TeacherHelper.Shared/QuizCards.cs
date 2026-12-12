using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TeacherHelper.Shared;

/// <summary>
/// One corrected question as a card: what the student answered, right in green, wrong in red, the right answers, and
/// the points. Drawn from <see cref="QuizReviewQuestion"/> in both programs: the teacher's report (PDF, the results'
/// "question" window) and the student's correction screen look the same.
/// </summary>
public static class QuizCards
{
    static readonly Brush Accent = Frozen(0x1E, 0x5A, 0xA8);
    static readonly Brush AccentLight = Frozen(0xEA, 0xF1, 0xFB);
    static readonly Brush Green = Frozen(0x2E, 0x9E, 0x62);
    static readonly Brush GreenLight = Frozen(0xE3, 0xF5, 0xEA);
    static readonly Brush Red = Frozen(0xD9, 0x53, 0x4F);
    static readonly Brush RedLight = Frozen(0xFB, 0xE6, 0xE5);
    static readonly Brush Orange = Frozen(0xE8, 0x9A, 0x2C);
    static readonly Brush OrangeLight = Frozen(0xFD, 0xF0, 0xDC);
    static readonly Brush Grey = Frozen(0x9A, 0x9A, 0x9A);
    static readonly Brush GreyLight = Frozen(0xEE, 0xEE, 0xEE);
    static readonly Brush Line = Frozen(0xE2, 0xE2, 0xE2);
    static readonly Brush Muted = Frozen(0x6B, 0x6B, 0x6B);

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public static Brush MarkFill(string mark) => mark switch
    {
        "correct" => Green,
        "partial" => Orange,
        "wrong" => Red,
        _ => GreyLight,
    };

    public static string Verdict(string mark) => mark switch
    {
        "correct" => L.T("صحيح"),
        "partial" => L.T("علامة جزئية"),
        "wrong" => L.T("خطأ"),
        _ => L.T("بدون إجابة"),
    };

    static Brush MarkInk(string mark) => mark.Length == 0 ? Muted : Brushes.White;

    static string Number(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.CurrentCulture);

    /// <summary>"2.5 / 3" kept in that order inside Arabic text (left-to-right marks).</summary>
    static string Fraction(double value, double outOf) => "‎" + Number(value) + " / " + Number(outOf) + "‎";

    /// <param name="images">Picture key → picture (null when missing).</param>
    /// <param name="pictureWidth">Widest a picture with gaps may be.</param>
    public static Border Card(QuizReviewQuestion q, Func<string?, BitmapSource?> images, double pictureWidth = 880)
    {
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var result = new Border
        {
            Background = MarkFill(q.Mark), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 3, 12, 3),
            Child = Label($"{Verdict(q.Mark)}    {Fraction(q.Earned, q.Points)}", MarkInk(q.Mark), bold: true),
        };
        DockPanel.SetDock(result, Dock.Left);
        top.Children.Add(result);
        // A gap after the result pill (without it "0 / 1" touched "Question 1")
        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
        title.Children.Add(new TextBlock { Text = L.T("السؤال {0}", q.Number), FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Accent, VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(Pill(Number(q.Points) + L.T(" ن"), AccentLight, Accent));
        if (q.Multiple && q.Kind.Length == 0) title.Children.Add(Pill(L.T("عدة إجابات صحيحة"), OrangeLight, Orange));
        if (q.Kind == QuizKinds.Order) title.Children.Add(Pill(L.T("ترتيب"), OrangeLight, Orange));
        if (q.Kind == QuizKinds.Gaps) title.Children.Add(Pill(L.T("ملء الفراغات"), OrangeLight, Orange));
        top.Children.Add(title);

        var body = new StackPanel();
        body.Children.Add(top);
        if (!string.IsNullOrWhiteSpace(q.Text))
            body.Children.Add(new TextBlock { Text = q.Text, FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), FlowDirection = L.FlowOf(q.Text) });
        if (q.Kind == QuizKinds.Order)
        {
            if (Picture(images(q.Image), 140) is { } orderPicture) body.Children.Add(orderPicture);
            OrderLines(body, q, images);
            return Framed(body);
        }
        if (q.Kind == QuizKinds.Gaps)
        {
            GapLines(body, q, images, pictureWidth);
            return Framed(body);
        }
        if (Picture(images(q.Image), 140) is { } picture) body.Children.Add(picture);

        // The answers are laid out in the question's direction, as in the quiz itself: an Arabic question in a French
        // program has its tick boxes on the right. The program's notes keep the program's direction.
        var answerFlow = L.FlowOf(!string.IsNullOrWhiteSpace(q.Text) ? q.Text : q.Answers.Select(c => c.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)));
        foreach (var a in q.Answers)
        {
            bool chosen = q.Given.Contains(a.Id);
            Brush back = chosen ? (a.Correct ? GreenLight : RedLight) : Brushes.White;
            Brush border = a.Correct ? Green : chosen ? Red : Line;
            string sign = a.Correct ? "✔" : "✘";
            string note = chosen && a.Correct ? L.T("اختارها — صحيحة")
                : chosen ? L.T("اختارها — خاطئة")
                : a.Correct ? L.T("إجابة صحيحة لم يخترها") : "";
            var line = new DockPanel { FlowDirection = answerFlow };
            var box = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(q.Multiple ? 4 : 12), Margin = new Thickness(0, 0, 10, 0),
                BorderThickness = new Thickness(2), BorderBrush = chosen ? border : Grey,
                Background = chosen ? border : Brushes.White, VerticalAlignment = VerticalAlignment.Center,
                Child = Label(chosen ? sign : "", Brushes.White, bold: true, center: true, size: 13),
            };
            DockPanel.SetDock(box, Dock.Left);
            line.Children.Add(box);
            var noteText = new TextBlock { Text = note, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = a.Correct ? Green : Red, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), FlowDirection = L.Flow };
            DockPanel.SetDock(noteText, Dock.Right);
            line.Children.Add(noteText);
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            if (Picture(images(a.Image), 70) is { } img) content.Children.Add(img);
            // A Latin answer under an Arabic question (or the other way round) keeps its own direction but sits beside the box
            if (!string.IsNullOrWhiteSpace(a.Text))
                content.Children.Add(new TextBlock
                {
                    Text = a.Text, FontSize = 15, TextWrapping = TextWrapping.Wrap, FlowDirection = L.FlowOf(a.Text),
                    TextAlignment = L.FlowOf(a.Text) == answerFlow ? TextAlignment.Left : TextAlignment.Right,
                });
            line.Children.Add(content);
            body.Children.Add(new Border
            {
                Background = back, BorderBrush = border, BorderThickness = new Thickness(chosen || a.Correct ? 1.5 : 1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 3, 0, 3), Child = line,
            });
        }
        return Framed(body);
    }

    static Border Framed(UIElement body) => new()
    {
        BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Background = Brushes.White,
        Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(28, 8, 28, 8), Child = body,
    };

    /// <summary>A word and / or a picture, small.</summary>
    static UIElement CardContent(QuizReviewAnswer? card, Func<string?, BitmapSource?> images, double pictureHeight = 40)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (card is null)
        {
            panel.Children.Add(Label("—", Muted));
            return panel;
        }
        if (Picture(images(card.Image), pictureHeight) is { } img)
        {
            img.Margin = new Thickness(0, 0, 6, 0);
            panel.Children.Add(img);
        }
        if (!string.IsNullOrWhiteSpace(card.Text)) panel.Children.Add(new TextBlock { Text = card.Text, FontSize = 15, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FlowDirection = L.FlowOf(card.Text) });
        return panel;
    }

    /// <summary>
    /// The student's order, each item by its two links (with the one before, with the one after; the start and the
    /// end of the list count): green = both right, orange = one, red = none (with its right place).
    /// </summary>
    static void OrderLines(StackPanel body, QuizReviewQuestion q, Func<string?, BitmapSource?> images)
    {
        var items = q.Answers;
        var links = q.OrderLinks();
        if (q.Given.Count == 0)
        {
            body.Children.Add(new TextBlock { Text = L.T("لم يرتب العناصر."), Foreground = Muted, FontSize = 14, Margin = new Thickness(0, 2, 0, 6) });
        }
        else
        {
            body.Children.Add(new TextBlock { Text = L.T("ترتيب التلميذ:"), FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 2, 0, 4) });
            var order = q.Given.Select(id => items.FirstOrDefault(a => a.Id == id)).Where(a => a is not null).Select(a => a!).ToList();
            for (int i = 0; i < order.Count; i++)
            {
                int right = items.IndexOf(order[i]);
                bool before = i < links.Count && links[i], after = i + 1 < links.Count && links[i + 1];
                bool good = before && after, half = before != after;
                Brush ink = good ? Green : half ? Orange : Red;
                var line = new DockPanel();
                var badge = new Border
                {
                    Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 10, 0),
                    Background = ink, VerticalAlignment = VerticalAlignment.Center,
                    Child = Label((i + 1).ToString(), Brushes.White, bold: true, center: true, size: 12.5),
                };
                DockPanel.SetDock(badge, Dock.Left);
                line.Children.Add(badge);
                var note = new TextBlock
                {
                    Text = good ? (right == i ? L.T("في مكانه") : L.T("صحيح مع ما قبله وما بعده"))
                        : before ? L.T("صحيح مع ما قبله فقط — مكانه الصحيح: {0}", right + 1)
                        : after ? L.T("صحيح مع ما بعده فقط — مكانه الصحيح: {0}", right + 1)
                        : L.T("في غير مكانه — مكانه الصحيح: {0}", right + 1),
                    FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                    Foreground = ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0),
                };
                DockPanel.SetDock(note, Dock.Right);
                line.Children.Add(note);
                line.Children.Add(CardContent(order[i], images, 50));
                body.Children.Add(new Border
                {
                    Background = good ? GreenLight : half ? OrangeLight : RedLight, BorderBrush = ink,
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 2, 0, 2), Child = line,
                });
            }
            // The mark counts the links, not "items in their place" (one item put first shifts all the others).
            int linked = links.Count(l => l), total = items.Count + 1;
            body.Children.Add(new TextBlock
            {
                Text = linked == total ? L.T("الترتيب صحيح.")
                    : L.T("الروابط الصحيحة: {0} من {1} (بين كل عنصرين، ومع بداية القائمة ونهايتها)؛ كل رابط صحيح جزءٌ من العلامة.", linked, total),
                Foreground = Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
            });
        }
        body.Children.Add(new TextBlock
        {
            Text = L.T("الترتيب الصحيح: ") + string.Join("  ←  ", items.Select((a, i) => $"{i + 1}. " + (string.IsNullOrWhiteSpace(a.Text) ? L.T("(صورة)") : a.Text.Trim()))),
            Foreground = Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
        });
    }

    /// <summary>The gaps filled by the student: on the picture (green / red boxes), or one line per gap.</summary>
    static void GapLines(StackPanel body, QuizReviewQuestion q, Func<string?, BitmapSource?> images, double pictureWidth)
    {
        var placed = new Dictionary<int, QuizReviewAnswer>();
        foreach (var entry in q.Given)
            if (QuizKinds.TryParseGap(entry, out int gap, out var id) && q.Answers.FirstOrDefault(a => a.Id == id) is { } card) placed[gap] = card;

        if (q.GapsOnImage && images(q.Image) is { } img)
        {
            double scale = Math.Min(1.5, Math.Min(pictureWidth / img.PixelWidth, 380.0 / img.PixelHeight));
            double w = img.PixelWidth * scale, h = img.PixelHeight * scale;
            var canvas = new Canvas { Width = w, Height = h, ClipToBounds = true };
            canvas.Children.Add(new Image { Source = img, Width = w, Height = h, Stretch = Stretch.Fill });
            foreach (var g in q.Gaps)
            {
                bool has = placed.TryGetValue(g.Number, out var card);
                bool right = has && q.IsRightCard(g.Number, card!.Id);
                double bw = Math.Max(20, g.W * w), bh = Math.Max(20, g.H * h);
                var color = !has ? Grey : right ? Green : Red;
                var box = new Border
                {
                    Width = bw, Height = bh, Background = q.GapsKeepPicture ? Brushes.Transparent : Brushes.White, BorderThickness = new Thickness(2.5),
                    BorderBrush = color,
                    Child = q.GapsKeepPicture
                        // the button stays visible: only its number, matching the lines below
                        ? new Border
                        {
                            Background = color, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 0, 4, 1),
                            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-6, -8, 0, 0),
                            Child = Label(g.Number.ToString(CultureInfo.InvariantCulture), Brushes.White, bold: true, size: 11),
                        }
                        : has
                            ? new Viewbox { Margin = new Thickness(2), Child = CardContent(card, images, 64) }
                            : Label(L.T("؟"), Grey, bold: true, center: true),
                };
                Canvas.SetLeft(box, g.X * w + (g.W * w - bw) / 2);
                Canvas.SetTop(box, g.Y * h + (g.H * h - bh) / 2);
                canvas.Children.Add(box);
            }
            body.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 2, 0, 8), Child = canvas });
        }
        else if (Picture(images(q.Image), 140) is { } picture) body.Children.Add(picture); // the text with its [1] [2] is above

        foreach (var gap in q.GapNumbers)
        {
            bool has = placed.TryGetValue(gap, out var card);
            bool right = has && q.IsRightCard(gap, card!.Id);
            var line = new DockPanel();
            var number = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(0, 0, 10, 0),
                Background = !has ? GreyLight : right ? Green : Red, VerticalAlignment = VerticalAlignment.Center,
                Child = Label(L.T("الفراغ ") + gap, has ? Brushes.White : Muted, bold: true, size: 12.5),
            };
            DockPanel.SetDock(number, Dock.Left);
            line.Children.Add(number);
            if (!right)
            {
                var correct = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                correct.Children.Add(Label(L.T("الصحيح: "), Green, bold: true, size: 12.5));
                correct.Children.Add(CardContent(q.Answers.FirstOrDefault(a => a.Gap == gap), images, 30));
                DockPanel.SetDock(correct, Dock.Right);
                line.Children.Add(correct);
            }
            line.Children.Add(has ? CardContent(card, images, 34) : Label(L.T("لم يملأه"), Muted));
            body.Children.Add(new Border
            {
                Background = !has ? Brushes.White : right ? GreenLight : RedLight, BorderBrush = !has ? Line : right ? Green : Red,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 2, 0, 2), Child = line,
            });
        }
    }

    static Border Pill(string text, Brush back, Brush ink) => new()
    {
        Background = back, CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(10, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center, Child = Label(text, ink, bold: true, size: 12),
    };

    static TextBlock Label(string text, Brush ink, bool bold = false, bool center = false, double size = 13.5) => new()
    {
        Text = text, Foreground = ink, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
        TextAlignment = center ? TextAlignment.Center : TextAlignment.Left,
    };

    static Image? Picture(BitmapSource? img, double maxHeight) =>
        img is null ? null
            : new Image { Source = img, MaxHeight = maxHeight, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 6), FlowDirection = FlowDirection.LeftToRight };

    /// <summary>A picture of the payload, decoded once per key (null if broken).</summary>
    public static Func<string?, BitmapSource?> Decoder(IDictionary<string, string> images)
    {
        var cache = new Dictionary<string, BitmapSource?>();
        return key =>
        {
            if (key is null || !images.TryGetValue(key, out var base64)) return null;
            if (cache.TryGetValue(key, out var known)) return known;
            BitmapSource? img = null;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
                bmp.EndInit();
                bmp.Freeze();
                img = bmp;
            }
            catch (Exception ex)
            {
                Log.Error("Quiz correction picture could not be shown", ex);
            }
            cache[key] = img;
            return img;
        };
    }
}
