using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Diagnostic.Presentation.Reports;
using Xunit;

namespace Diagnostic.Presentation.Tests;

public class PdfDocumentWriterTests
{
    // The writer checks only the JPEG start marker; these bytes stand in for an image.
    private static PdfPageImage Page(int filler = 10)
    {
        var bytes = new byte[filler + 4];
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[^2] = 0xFF;
        bytes[^1] = 0xD9;
        return new PdfPageImage(bytes, 1587, 2245);
    }

    // Latin-1 maps every byte to one character, so offsets in the text equal offsets in the file.
    private static string AsText(byte[] pdf) => Encoding.Latin1.GetString(pdf);

    [Fact]
    public void TheFile_HasPdfHeaderAndEofMarker()
    {
        var text = AsText(PdfDocumentWriter.Write(new[] { Page() }, "Report"));

        Assert.StartsWith("%PDF-1.4\n", text);
        Assert.EndsWith("%%EOF\n", text);
    }

    [Fact]
    public void PageCount_MatchesTheNumberOfImages()
    {
        var text = AsText(PdfDocumentWriter.Write(new[] { Page(), Page(20), Page(30) }, "Report"));

        Assert.Contains("/Count 3", text);
        Assert.Equal(3, Regex.Matches(text, "/Type /Page /Parent").Count);
        Assert.Equal(3, Regex.Matches(text, "/Subtype /Image").Count);
    }

    [Fact]
    public void TheCrossReferenceTable_PointsAtEveryObject()
    {
        var text = AsText(PdfDocumentWriter.Write(new[] { Page(), Page(25) }, "Report"));

        var startXref = long.Parse(
            Regex.Match(text, @"startxref\n(\d+)\n").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.Equal("xref", text.Substring((int)startXref, 4));

        var entries = Regex.Matches(text, @"(\d{10}) 00000 n \n");
        Assert.Equal(1 + 2 + (2 * 3), entries.Count); // catalog, page tree, three objects per page, info
        for (var i = 0; i < entries.Count; i++)
        {
            var offset = int.Parse(entries[i].Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.StartsWith($"{i + 1} 0 obj", text.Substring(offset, 12));
        }
    }

    [Fact]
    public void TheImageLength_MatchesTheBytesWritten()
    {
        var page = Page(40);
        var text = AsText(PdfDocumentWriter.Write(new[] { page }, "Report"));

        Assert.Contains($"/Length {page.Jpeg.Length} >>", text);
        Assert.Contains($"/Width {page.PixelWidth} ", text);
        Assert.Contains($"/Height {page.PixelHeight} ", text);
    }

    [Fact]
    public void TheTitle_IsStoredAsUtf16HexSoArabicSurvives()
    {
        var text = AsText(PdfDocumentWriter.Write(new[] { Page() }, "تقرير"));

        Assert.Contains("/Title <FEFF062A0642", text);
    }

    [Fact]
    public void TheOutput_IsDeterministic()
    {
        var first = PdfDocumentWriter.Write(new[] { Page() }, "Report");
        var second = PdfDocumentWriter.Write(new[] { Page() }, "Report");

        Assert.Equal(first, second);
    }

    [Fact]
    public void NoPages_IsRejected()
        => Assert.Throws<ArgumentException>(() => PdfDocumentWriter.Write(Array.Empty<PdfPageImage>(), "Report"));

    [Fact]
    public void DataThatIsNotAJpeg_IsRejected()
        => Assert.Throws<ArgumentException>(
            () => PdfDocumentWriter.Write(new[] { new PdfPageImage(new byte[] { 1, 2, 3, 4 }, 10, 10) }, "Report"));

    [Fact]
    public void ANonPositivePixelSize_IsRejected()
        => Assert.Throws<ArgumentException>(
            () => PdfDocumentWriter.Write(new[] { new PdfPageImage(Page().Jpeg, 0, 10) }, "Report"));
}
