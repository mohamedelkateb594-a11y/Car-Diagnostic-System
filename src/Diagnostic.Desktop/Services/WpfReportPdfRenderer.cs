using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Diagnostic.Presentation.Reports;

namespace Diagnostic.Desktop.Services;

/// <summary>
/// Draws a <see cref="ReportModel"/> with WPF (so Arabic shaping and right-to-left layout are the ones the screens use),
/// splits it into A4 pages and writes them with <see cref="PdfDocumentWriter"/>. No third-party library is used.
/// Each page is an image: the text in the PDF cannot be selected or searched. Must run on the UI (STA) thread.
/// </summary>
public sealed class WpfReportPdfRenderer : IReportPdfRenderer
{
    // A4 at 96 DPI (WPF device-independent units); the page images are drawn at twice that resolution.
    private const double PageWidth = 793.7;
    private const double PageHeight = 1122.5;
    private const double RenderDpi = 192;
    private const int JpegQuality = 92;
    private const int MaxPages = 200;

    public byte[] Render(ReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            throw new PdfRenderException("The PDF can only be drawn on the user-interface thread.");
        }

        try
        {
            var pages = Paginate(BuildDocument(model));
            return PdfDocumentWriter.Write(pages, model.Title);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or IOException)
        {
            throw new PdfRenderException(ex.Message, ex);
        }
    }

    internal static FlowDocument BuildDocument(ReportModel model)
    {
        var gray = new SolidColorBrush(Color.FromRgb(0xBB, 0xBB, 0xBB));
        var light = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE));

        var document = new FlowDocument
        {
            PageWidth = PageWidth,
            PageHeight = PageHeight,
            PagePadding = new Thickness(48),
            ColumnWidth = PageWidth,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1B)),
            FlowDirection = model.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };

        document.Blocks.Add(new Paragraph(new Run(model.Title))
        {
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8),
        });

        if (model.Banner is not null)
        {
            document.Blocks.Add(new Paragraph(new Run(model.Banner))
            {
                FontWeight = FontWeights.SemiBold,
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF3, 0xCD)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0xB6, 0x56)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 8),
            });
        }

        document.Blocks.Add(new Paragraph(new Run(model.GeneratedText)) { Margin = new Thickness(0, 0, 0, 8) });

        if (model.Notice is not null)
        {
            document.Blocks.Add(new Paragraph(new Run(model.Notice)));
        }

        foreach (var section in model.Sections)
        {
            document.Blocks.Add(new Paragraph(new Run(section.Heading))
            {
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 18, 0, 6),
                KeepWithNext = true,
            });

            if (section.Text is not null)
            {
                document.Blocks.Add(new Paragraph(new Run(section.Text)));
            }

            if (section.Table is { } table)
            {
                document.Blocks.Add(BuildTable(table, gray, light));
            }
        }

        return document;
    }

    private static Table BuildTable(ReportTable source, Brush border, Brush headerBackground)
    {
        var columns = Math.Max(source.Header.Count, source.Rows.Count == 0 ? 0 : source.Rows.Max(row => row.Count));
        columns = Math.Max(columns, 1);

        var table = new Table { CellSpacing = 0 };
        for (var i = 0; i < columns; i++)
        {
            // Key/value tables give the value column twice the width of the label column.
            var weight = source.FirstColumnIsLabel && i == 1 ? 2 : 1;
            table.Columns.Add(new TableColumn { Width = new GridLength(weight, GridUnitType.Star) });
        }

        var group = new TableRowGroup();
        table.RowGroups.Add(group);

        if (source.Header.Count > 0)
        {
            var header = new TableRow { Background = headerBackground };
            for (var i = 0; i < columns; i++)
            {
                header.Cells.Add(Cell(i < source.Header.Count ? source.Header[i] : string.Empty, true, border));
            }

            group.Rows.Add(header);
        }

        foreach (var row in source.Rows)
        {
            var tableRow = new TableRow();
            for (var i = 0; i < columns; i++)
            {
                var isLabel = source.FirstColumnIsLabel && i == 0;
                var cell = Cell(i < row.Count ? row[i] : string.Empty, isLabel, border);
                if (isLabel)
                {
                    cell.Background = headerBackground;
                }

                tableRow.Cells.Add(cell);
            }

            group.Rows.Add(tableRow);
        }

        return table;
    }

    private static TableCell Cell(string text, bool bold, Brush border)
    {
        var paragraph = new Paragraph(new Run(text)) { Margin = new Thickness(0) };
        if (bold)
        {
            paragraph.FontWeight = FontWeights.Bold;
        }

        return new TableCell(paragraph)
        {
            BorderBrush = border,
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(5),
        };
    }

    private static List<PdfPageImage> Paginate(FlowDocument document)
    {
        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
        paginator.PageSize = new Size(PageWidth, PageHeight);

        var pixelWidth = (int)Math.Ceiling(PageWidth * RenderDpi / 96.0);
        var pixelHeight = (int)Math.Ceiling(PageHeight * RenderDpi / 96.0);
        var pages = new List<PdfPageImage>();

        for (var index = 0; index < MaxPages; index++)
        {
            var page = paginator.GetPage(index);
            if (ReferenceEquals(page, DocumentPage.Missing))
            {
                break;
            }

            try
            {
                pages.Add(Capture(page, pixelWidth, pixelHeight));
            }
            finally
            {
                page.Dispose();
            }

            if (paginator.IsPageCountValid && index + 1 >= paginator.PageCount)
            {
                break;
            }
        }

        if (pages.Count == 0)
        {
            throw new PdfRenderException("The report has no pages.");
        }

        return pages;
    }

    private static PdfPageImage Capture(DocumentPage page, int pixelWidth, int pixelHeight)
    {
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, RenderDpi, RenderDpi, PixelFormats.Pbgra32);

        // White paper first: the page visual itself is transparent.
        var paper = new DrawingVisual();
        using (var context = paper.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, PageWidth, PageHeight));
        }

        bitmap.Render(paper);
        bitmap.Render(page.Visual);

        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return new PdfPageImage(stream.ToArray(), pixelWidth, pixelHeight);
    }
}
