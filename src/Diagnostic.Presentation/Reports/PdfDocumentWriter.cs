using System.Globalization;
using System.Text;

namespace Diagnostic.Presentation.Reports;

/// <summary>One page of the PDF: a baseline JPEG that fills the whole page.</summary>
public sealed record PdfPageImage(byte[] Jpeg, int PixelWidth, int PixelHeight);

/// <summary>
/// Writes a PDF 1.4 file in which every page is one full-page JPEG image. It needs no third-party library, so there is
/// no license to check, and Arabic text keeps the shaping and direction WPF gave it when the page was drawn.
/// Limitation, by design of this first version: the text on the pages is not selectable or searchable.
/// The output is deterministic (no timestamps, no random ids).
/// </summary>
public static class PdfDocumentWriter
{
    public const double A4WidthPoints = 595.28;
    public const double A4HeightPoints = 841.89;

    public static byte[] Write(IReadOnlyList<PdfPageImage> pages, string title)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(title);
        if (pages.Count == 0)
        {
            throw new ArgumentException("A PDF needs at least one page.", nameof(pages));
        }

        foreach (var page in pages)
        {
            if (page.Jpeg is not { Length: > 2 } || page.Jpeg[0] != 0xFF || page.Jpeg[1] != 0xD8)
            {
                throw new ArgumentException("Every page must hold JPEG data.", nameof(pages));
            }

            if (page.PixelWidth <= 0 || page.PixelHeight <= 0)
            {
                throw new ArgumentException("Every page needs a positive pixel size.", nameof(pages));
            }
        }

        using var stream = new MemoryStream();
        var offsets = new List<long>();

        Raw(stream, "%PDF-1.4\n");
        stream.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }); // binary marker comment

        // Object numbers: 1 catalog, 2 page tree, then three per page (page, contents, image), the info dictionary last.
        var infoNumber = 3 + (pages.Count * 3);
        var kids = new StringBuilder();
        for (var i = 0; i < pages.Count; i++)
        {
            kids.Append(PageObject(i)).Append(" 0 R ");
        }

        Begin(stream, offsets, 1);
        Raw(stream, "<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        Begin(stream, offsets, 2);
        Raw(stream, $"<< /Type /Pages /Kids [{kids.ToString().TrimEnd()}] /Count {pages.Count.ToString(CultureInfo.InvariantCulture)} >>\nendobj\n");

        var width = Number(A4WidthPoints);
        var height = Number(A4HeightPoints);
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var pageNo = PageObject(i);
            var contentNo = pageNo + 1;
            var imageNo = pageNo + 2;

            Begin(stream, offsets, pageNo);
            Raw(stream,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] " +
                $"/Resources << /XObject << /Im0 {imageNo} 0 R >> >> /Contents {contentNo} 0 R >>\nendobj\n");

            var drawing = Encoding.ASCII.GetBytes($"q {width} 0 0 {height} 0 0 cm /Im0 Do Q");
            Begin(stream, offsets, contentNo);
            Raw(stream, $"<< /Length {drawing.Length.ToString(CultureInfo.InvariantCulture)} >>\nstream\n");
            stream.Write(drawing);
            Raw(stream, "\nendstream\nendobj\n");

            Begin(stream, offsets, imageNo);
            Raw(stream,
                $"<< /Type /XObject /Subtype /Image /Width {page.PixelWidth.ToString(CultureInfo.InvariantCulture)} " +
                $"/Height {page.PixelHeight.ToString(CultureInfo.InvariantCulture)} /ColorSpace /DeviceRGB " +
                $"/BitsPerComponent 8 /Filter /DCTDecode /Length {page.Jpeg.Length.ToString(CultureInfo.InvariantCulture)} >>\nstream\n");
            stream.Write(page.Jpeg);
            Raw(stream, "\nendstream\nendobj\n");
        }

        Begin(stream, offsets, infoNumber);
        Raw(stream, $"<< /Title {HexString(title)} /Producer (Car Diagnostic System) >>\nendobj\n");

        var xrefOffset = stream.Position;
        var count = infoNumber + 1;
        Raw(stream, $"xref\n0 {count.ToString(CultureInfo.InvariantCulture)}\n");
        Raw(stream, "0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Raw(stream, offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        }

        Raw(stream,
            $"trailer\n<< /Size {count.ToString(CultureInfo.InvariantCulture)} /Root 1 0 R /Info {infoNumber.ToString(CultureInfo.InvariantCulture)} 0 R >>\n" +
            $"startxref\n{xrefOffset.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n");

        return stream.ToArray();
    }

    private static int PageObject(int pageIndex) => 3 + (pageIndex * 3);

    // Records where the object starts. Objects must be written in number order, which the cross-reference table relies on.
    private static void Begin(MemoryStream stream, List<long> offsets, int number)
    {
        if (number != offsets.Count + 1)
        {
            throw new InvalidOperationException("PDF objects must be written in order.");
        }

        offsets.Add(stream.Position);
        Raw(stream, number.ToString(CultureInfo.InvariantCulture) + " 0 obj\n");
    }

    private static void Raw(Stream stream, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    // UTF-16BE with byte order mark, as a PDF hex string, so any title (Arabic included) is stored correctly.
    private static string HexString(string text)
    {
        var bytes = Encoding.BigEndianUnicode.GetBytes(text);
        var sb = new StringBuilder("<FEFF");
        foreach (var b in bytes)
        {
            sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }

        return sb.Append('>').ToString();
    }
}
