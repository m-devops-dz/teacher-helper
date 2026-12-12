using TeacherHelper.Shared;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TeacherHelper.Teacher;

/// <summary>
/// A student's report on A4 pages, to print: the questions in two columns (right one first), drawn a little smaller
/// than on screen, as many as fit. The first page has the quiz header with the name and mark, the others a short
/// reminder of both; every page says "page i of n". The cards are those of the student's correction (<see cref="QuizCards"/>).
/// </summary>
static partial class ReportPainter
{
    /// <summary>A4 proportions (210 × 297 mm), at the student page's width.</summary>
    public const double PageWidth = 1000, PageHeight = PageWidth * 297 / 210;

    /// <summary>Page sides, space between the columns, a column's width.</summary>
    const double Side = 20, Gap = 16, ColumnWidth = (PageWidth - 2 * Side - Gap) / 2;

    /// <summary>The question cards at this size (text 16 → 12.8 px; about 7.5 pt printed).</summary>
    const double CardScale = 0.8;
    static readonly FontFamily PageFont = new("Segoe UI, Tahoma");

    /// <summary>The pages laid out and drawn (UI thread). Frozen bitmaps: they can be encoded on any thread.</summary>
    public static List<BitmapSource> RenderStudentPages(QuizSession s, QuizRow row) =>
        StudentPages(s, row).Select(p => Render(p)).ToList();

    public static List<FrameworkElement> StudentPages(QuizSession s, QuizRow row)
    {
        var quiz = s.Quiz;
        double cardWidth = ColumnWidth / CardScale;
        var cards = new List<FrameworkElement>();
        for (int i = 0; i < quiz.Questions.Count; i++)
        {
            var q = quiz.Questions[i];
            row.Answers.TryGetValue(q.Id, out var ticked);
            // The card's padding (18 + 18) and frame: its picture fits inside.
            var card = QuestionCard(i + 1, q, ticked ?? new List<string>(), row.Cells[i], cardWidth - 40);
            card.Margin = new Thickness(0);
            card.Width = cardWidth;
            cards.Add(Smaller(card));
        }

        // The tops and the footer do not depend on the page number's digits: measured once.
        double first = Height(FirstTop(s, row)), next = Height(NextTop(s, row)), foot = Height(Footer(1, 1, row));
        var pages = new List<List<FrameworkElement>[]>();
        var columns = NewPage();
        int column = 0;
        double full = PageHeight - first - foot - 8, room = full;
        List<FrameworkElement>[] NewPage()
        {
            var page = new[] { new List<FrameworkElement>(), new List<FrameworkElement>() };
            pages.Add(page);
            return page;
        }
        foreach (var card in cards)
        {
            double h = Height(card, ColumnWidth);
            if (columns[column].Count > 0 && h > room)
            {
                if (column == 0) column = 1;
                else
                {
                    columns = NewPage();
                    column = 0;
                    full = PageHeight - next - foot - 8;
                }
                room = full;
            }
            // A question taller than a whole column (a big picture): made smaller to fit.
            columns[column].Add(h <= room ? card : new Viewbox { Child = card, Height = room, Width = ColumnWidth, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
            room -= Math.Min(h, room);
        }
        var legend = Smaller(Legend());
        if (Height(legend, ColumnWidth) <= room) columns[column].Add(legend);

        var result = new List<FrameworkElement>();
        for (int p = 0; p < pages.Count; p++)
        {
            var page = new DockPanel { Width = PageWidth, Height = PageHeight, Background = Brushes.White, LastChildFill = true };
            var top = p == 0 ? FirstTop(s, row) : NextTop(s, row);
            DockPanel.SetDock(top, Dock.Top);
            page.Children.Add(top);
            var footer = Footer(p + 1, pages.Count, row);
            DockPanel.SetDock(footer, Dock.Bottom);
            page.Children.Add(footer);
            // Right to left: the first column is on the right.
            var body = new Grid { Margin = new Thickness(Side, 0, Side, 0), VerticalAlignment = VerticalAlignment.Top };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColumnWidth) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gap) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColumnWidth) });
            for (int c = 0; c < 2; c++)
            {
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
                foreach (var e in pages[p][c]) stack.Children.Add(e);
                Grid.SetColumn(stack, c * 2);
                body.Children.Add(stack);
            }
            page.Children.Add(body);
            result.Add(page);
        }
        return result;
    }

    /// <summary>Drawn at <see cref="CardScale"/>, with a little space under it.</summary>
    static FrameworkElement Smaller(UIElement e) => new Border
    {
        Child = e, LayoutTransform = new ScaleTransform(CardScale, CardScale), Margin = new Thickness(0, 0, 0, 7),
    };

    static FrameworkElement FirstTop(QuizSession s, QuizRow row) => new StackPanel { Children = { Header(s, null), Who(row) } };

    /// <summary>Pages after the first: the name and the mark on one line, over a thin line.</summary>
    static FrameworkElement NextTop(QuizSession s, QuizRow row)
    {
        var line = new DockPanel { Margin = new Thickness(28, 18, 28, 6) };
        var mark = Label(QuizText.Fraction(row.Score, row.OutOf), Accent, bold: true, size: 16);
        mark.FlowDirection = FlowDirection.LeftToRight;
        DockPanel.SetDock(mark, Dock.Right);
        line.Children.Add(mark);
        line.Children.Add(new TextBlock
        {
            Inlines =
            {
                new Run(row.Name ?? "—") { FontWeight = FontWeights.Bold, FontSize = 17 },
                new Run("    " + s.Quiz.Title + (s.Setup.Describe() is { Length: > 0 } d ? " — " + d : "")) { Foreground = Muted, FontSize = 13 },
            },
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        });
        return new Border { BorderBrush = Accent, BorderThickness = new Thickness(0, 0, 0, 2), Margin = new Thickness(0, 0, 0, 6), Child = line };
    }

    static FrameworkElement Footer(int page, int pages, QuizRow row) => new TextBlock
    {
        Text = L.T("الصفحة {0} من {1}", page, pages) + (row.Name is { } n ? "    —    " + n : ""),
        Foreground = Muted, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 14),
    };

    /// <summary>
    /// Height at the page's width, in the page's font and direction (the cards are measured before being put on a
    /// page; text measured left-to-right first came out mirrored on the right-to-left page).
    /// </summary>
    static double Height(UIElement e, double width = PageWidth)
    {
        TextElement.SetFontFamily(e, PageFont);
        if (e is FrameworkElement fe) fe.FlowDirection = L.Flow;
        e.Measure(new Size(width, double.PositiveInfinity));
        return e.DesiredSize.Height;
    }

    /// <summary>JPEG of a page (white background, no transparency). Any thread: the bitmap is frozen.</summary>
    public static byte[] Jpeg(BitmapSource page, int quality = 80)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(page, PixelFormats.Bgr24, null, 0)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

/// <summary>A page of a PDF: a JPEG covering the whole A4 page.</summary>
sealed class PdfPage
{
    public PdfPage(byte[] jpeg, int width, int height)
    {
        Jpeg = jpeg;
        Width = width;
        Height = height;
    }

    public byte[] Jpeg { get; }
    public int Width { get; }
    public int Height { get; }
}

/// <summary>
/// The smallest PDF that prints well: one picture per A4 page (no fonts to embed, so Arabic shows exactly as drawn
/// by WPF). No library: catalog, page tree, then for each page the page, its JPEG (DCTDecode) and the one-line
/// content that draws it over the page.
/// </summary>
static class PdfWriter
{
    const string A4 = "595.28 841.89"; // in points

    public static void Write(string path, IReadOnlyList<PdfPage> pages)
    {
        var tmp = path + ".tmp";
        int count = 2 + pages.Count * 3;
        var offsets = new long[count + 1];
        using (var file = File.Create(tmp))
        {
            void W(string s)
            {
                var b = Encoding.ASCII.GetBytes(s);
                file.Write(b, 0, b.Length);
            }
            void Obj(int n)
            {
                offsets[n] = file.Position;
                W(n.ToString(CultureInfo.InvariantCulture) + " 0 obj\n");
            }
            W("%PDF-1.4\n");
            file.Write(new byte[] { (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' }, 0, 6); // binary file marker

            Obj(1);
            W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            Obj(2);
            W("<< /Type /Pages /Count " + pages.Count + " /Kids [" + string.Join(" ", pages.Select((_, i) => (3 + i * 3) + " 0 R")) + "] >>\nendobj\n");
            for (int i = 0; i < pages.Count; i++)
            {
                int page = 3 + i * 3, image = page + 1, content = page + 2;
                Obj(page);
                W($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {A4}] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>\nendobj\n");
                var jpeg = pages[i].Jpeg;
                Obj(image);
                W($"<< /Type /XObject /Subtype /Image /Width {pages[i].Width} /Height {pages[i].Height} /ColorSpace /DeviceRGB " +
                  $"/BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
                file.Write(jpeg, 0, jpeg.Length);
                W("\nendstream\nendobj\n");
                var draw = "q " + A4.Replace(" ", " 0 0 ") + " 0 0 cm /Im0 Do Q";
                Obj(content);
                W($"<< /Length {draw.Length} >>\nstream\n{draw}\nendstream\nendobj\n");
            }
            long xref = file.Position;
            W($"xref\n0 {count + 1}\n0000000000 65535 f \n");
            for (int n = 1; n <= count; n++) W(offsets[n].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
            W($"trailer\n<< /Size {count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }
}
