namespace Diagnostic.Presentation.Reports;

/// <summary>The PDF could not be produced. The message is shown to the user as the failure detail.</summary>
public sealed class PdfRenderException : Exception
{
    public PdfRenderException(string message)
        : base(message)
    {
    }

    public PdfRenderException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Turns a <see cref="ReportModel"/> into a PDF file. The view model depends only on this interface, so the
/// renderer can be replaced (for example by a text-based PDF library once one with a suitable license is chosen)
/// without touching the screen.
/// </summary>
public interface IReportPdfRenderer
{
    /// <exception cref="PdfRenderException">The report could not be rendered.</exception>
    byte[] Render(ReportModel model);
}
