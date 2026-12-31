using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Timetabling.Infrastructure.Export;

/// <summary>
/// A PDF of A4 landscape pages with a title line, a table and "Page x of y" (FR-047, D-83). It holds the drawing only;
/// what is on the pages is decided by <see cref="TimetablePdf"/>. PDFsharp 6.2.4 (MIT licence) writes the file.
/// </summary>
internal sealed class PdfReport : IDisposable
{
    public sealed record Column(string Header, double Width);

    private const double Margin = 28, PadX = 4, PadY = 3;
    private static readonly XSize A4Landscape = new(841.89, 595.28);
    public const double ContentWidth = 841.89 - 2 * Margin;
    private static readonly double Bottom = A4Landscape.Height - Margin - 14;   // the footer is below

    private static readonly XPen Line = new(XColor.FromArgb(150, 150, 150), 0.5);
    private static readonly XBrush HeaderFill = new XSolidBrush(XColor.FromArgb(217, 217, 217));   // as in the workbook
    private static readonly XBrush GroupFill = new XSolidBrush(XColor.FromArgb(238, 238, 238));

    /// <summary>One font for every machine: the server's Linux container has no fonts, so both faces are embedded in this assembly.</summary>
    private sealed class EmbeddedFonts : IFontResolver
    {
        public const string Family = "DejaVuSansCondensed";
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) => new(bold ? Family + "-Bold" : Family);
        public byte[] GetFont(string faceName)
        {
            using var file = typeof(PdfReport).Assembly.GetManifestResourceStream($"Timetabling.Infrastructure.{faceName}.ttf")
                ?? throw new InvalidOperationException($"Font {faceName} is not embedded.");
            using var ms = new MemoryStream();
            file.CopyTo(ms);
            return ms.ToArray();
        }
    }

    /// <summary>PDFsharp asks one resolver per process; it must be set before the first font is made.</summary>
    private static XFont Font(double size, XFontStyleEx style = XFontStyleEx.Regular)
    {
        GlobalFontSettings.FontResolver ??= new EmbeddedFonts();
        return new XFont(EmbeddedFonts.Family, size, style);
    }

    public static readonly XFont Bold = Font(8.5, XFontStyleEx.Bold);
    public static readonly XFont Normal = Font(8.5);
    public static readonly XFont Small = Font(7.5);
    private static readonly XFont TitleFont = Font(13, XFontStyleEx.Bold);

    private readonly PdfDocument document = new();
    private readonly string info;
    private XGraphics g = null!;
    private double y;

    public PdfReport(string title, string info, DateTimeOffset createdAt)
    {
        this.info = info;
        document.Info.Title = title;
        document.Info.CreationDate = createdAt.UtcDateTime;
    }

    private double Left => Bottom - y;

    /// <summary>Starts a page. With <paramref name="bookmark"/> it can be opened from the reader's list of contents.</summary>
    public void NewPage(string title, string? bookmark = null)
    {
        g?.Dispose();
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(A4Landscape.Width);
        page.Height = XUnit.FromPoint(A4Landscape.Height);
        if (bookmark is not null) document.Outlines.Add(bookmark, page, true);
        g = XGraphics.FromPdfPage(page);
        y = Margin;
        foreach (var (text, font) in new[] { (title, TitleFont), (info, Small) })
            foreach (var line in Wrap(text, font, ContentWidth))
            {
                g.DrawString(line, font, XBrushes.Black, Margin, y, XStringFormats.TopLeft);
                y += font.GetHeight() + 1;
            }
        y += 5;
    }

    public void Text(string text)
    {
        g.DrawString(ArabicText.ForDrawing(text), Normal, XBrushes.Black, Margin, y, XStringFormats.TopLeft);
        y += Normal.GetHeight() + 4;
    }

    private void Header(IReadOnlyList<Column> columns)
    {
        var x = Margin;
        var height = Bold.GetHeight() + 2 * PadY;
        foreach (var c in columns)
        {
            g.DrawRectangle(Line, HeaderFill, x, y, c.Width, height);
            g.DrawString(c.Header, Bold, XBrushes.Black, x + PadX, y + PadY, XStringFormats.TopLeft);
            x += c.Width;
        }
        y += height;
    }

    // ---- Lists -------------------------------------------------------------------------------------------------

    /// <summary>
    /// A table that continues on new pages with its header. A group with a name gets a line of its own, which is repeated
    /// when the group continues on the next page and never stands alone at the bottom of one.
    /// </summary>
    public void Table(string title, IReadOnlyList<Column> columns, IEnumerable<(string? Name, IReadOnlyList<string[]> Rows)> groups)
    {
        Header(columns);
        var groupHeight = Bold.GetHeight() + 2 * PadY;
        foreach (var (name, rows) in groups)
        {
            var drawn = false;
            foreach (var row in rows)
            {
                var cells = row.Select((text, i) => Wrap(text, Normal, columns[i].Width - 2 * PadX)).ToList();
                var height = cells.Max(c => c.Count) * Normal.GetHeight() + 2 * PadY;
                if (Left < height + (drawn || name is null ? 0 : groupHeight))
                {
                    NewPage(title);
                    Header(columns);
                    if (drawn && name is not null) Group($"{name} (continued)");
                }
                if (!drawn && name is not null) Group(name);
                drawn = true;

                var x = Margin;
                for (var i = 0; i < cells.Count; i++)
                {
                    g.DrawRectangle(Line, x, y, columns[i].Width, height);
                    DrawLines(cells[i], Normal, x + PadX, y + PadY);
                    x += columns[i].Width;
                }
                y += height;
            }
        }

        void Group(string text)
        {
            g.DrawRectangle(Line, GroupFill, Margin, y, columns.Sum(c => c.Width), groupHeight);
            g.DrawString(ArabicText.ForDrawing(text), Bold, XBrushes.Black, Margin + PadX, y + PadY, XStringFormats.TopLeft);
            y += groupHeight;
        }
    }

    // ---- Grid --------------------------------------------------------------------------------------------------

    /// <summary>One box of the grid; it covers <c>Length</c> slot columns from <c>Slot</c> (1-based).</summary>
    public sealed record Box(int Slot, int Length, string Text, string Detail);

    /// <summary>
    /// A timetable grid: one row per lane, one column per slot. The rows share the height of the page when they fit on
    /// one page; otherwise they are as low as their text allows and the grid continues on the next page.
    /// </summary>
    public void Grid(string title, string corner, IReadOnlyList<string> slots, IReadOnlyList<(string Label, IReadOnlyList<Box> Boxes)> rows)
    {
        const double labelWidth = 62, tallest = 34;
        var slotWidth = (ContentWidth - labelWidth) / slots.Count;
        var columns = slots.Select(s => new Column(s, slotWidth)).Prepend(new Column(corner, labelWidth)).ToList();
        Header(columns);

        var prepared = rows.Select(r =>
        {
            var boxes = r.Boxes.Select(b =>
            {
                var first = Math.Max(1, b.Slot);
                var last = Math.Min(slots.Count, b.Slot + Math.Max(1, b.Length) - 1);
                var width = (last - first + 1) * slotWidth;
                return (X: Margin + labelWidth + (first - 1) * slotWidth, Width: width,
                    Text: Wrap(b.Text, Bold, width - 2 * PadX), Detail: Wrap(b.Detail, Small, width - 2 * PadX));
            }).Where(b => b.Width > 0).ToList();
            var label = Wrap(r.Label, Bold, labelWidth - 2 * PadX);
            var height = boxes.Select(b => b.Text.Count * Bold.GetHeight() + b.Detail.Count * Small.GetHeight())
                .Append(label.Count * Bold.GetHeight()).Max() + 2 * PadY;
            return (Label: label, Boxes: boxes, Height: height);
        }).ToList();
        var share = Left / Math.Max(1, rows.Count);
        var minimum = prepared.All(r => r.Height <= share) ? Math.Min(tallest, share) : 0;

        foreach (var row in prepared)
        {
            var height = Math.Max(row.Height, minimum);
            if (Left < height - 0.01)
            {
                NewPage($"{title} (continued)");
                Header(columns);
            }
            var x = Margin;
            foreach (var c in columns) { g.DrawRectangle(Line, x, y, c.Width, height); x += c.Width; }
            DrawLines(row.Label, Bold, Margin + PadX, y + PadY);
            foreach (var b in row.Boxes)
            {
                g.DrawRectangle(Line, XBrushes.White, b.X, y, b.Width, height);   // hides the line inside a 3-hour block (D-39)
                var next = DrawLines(b.Text, Bold, b.X + PadX, y + PadY);
                DrawLines(b.Detail, Small, b.X + PadX, next);
            }
            y += height;
        }
    }

    // ---- Text --------------------------------------------------------------------------------------------------

    private double DrawLines(List<string> lines, XFont font, double x, double top)
    {
        foreach (var line in lines)
        {
            g.DrawString(line, font, XBrushes.Black, x, top, XStringFormats.TopLeft);
            top += font.GetHeight();
        }
        return top;
    }

    /// <summary>Breaks a text into lines that fit, at spaces, or inside a word that is wider than the line. The lines are ready to draw.</summary>
    private List<string> Wrap(string text, XFont font, double width)
    {
        bool Fits(string s) => g.MeasureString(ArabicText.ForDrawing(s), font).Width <= width;
        var lines = new List<string>();
        var line = "";
        foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var word = part;
            if (line.Length > 0 && Fits($"{line} {word}")) { line += " " + word; continue; }
            if (line.Length > 0) lines.Add(line);
            while (!Fits(word) && word.Length > 1)
            {
                var n = word.Length - 1;
                while (n > 1 && !Fits(word[..n])) n--;
                lines.Add(word[..n]);
                word = word[n..];
            }
            line = word;
        }
        lines.Add(line);
        return lines.Select(ArabicText.ForDrawing).ToList();
    }

    public byte[] ToBytes()
    {
        g.Dispose();
        for (var i = 0; i < document.PageCount; i++)
        {
            using var footer = XGraphics.FromPdfPage(document.Pages[i]);
            footer.DrawString($"Page {i + 1} of {document.PageCount}", Small, XBrushes.Black,
                new XRect(Margin, Bottom + 4, ContentWidth, 12), XStringFormats.TopRight);
        }
        using var ms = new MemoryStream();
        document.Save(ms, false);
        return ms.ToArray();
    }

    public void Dispose()
    {
        g?.Dispose();
        document.Dispose();
    }
}
