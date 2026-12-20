namespace Diagnostic.Presentation.Reports;

/// <summary>
/// Saves a report to disk. The view model never touches the file system or a dialog itself,
/// so it can be tested without WPF.
/// </summary>
public interface IReportFileService
{
    /// <summary>Asks the user where to save. Returns null when the user cancels.</summary>
    string? PickSavePath(string suggestedFileName);

    /// <summary>Writes the report. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> on failure.</summary>
    void Write(string path, string content);

    /// <summary>
    /// Asks the user where to save a PDF. Returns null when the user cancels. A service that cannot save PDF files
    /// keeps this default, which behaves as a cancelled dialog.
    /// </summary>
    string? PickPdfSavePath(string suggestedFileName) => null;

    /// <summary>Writes binary content (the PDF). Same failure behavior as <see cref="Write"/>.</summary>
    void WriteBytes(string path, byte[] content)
        => throw new NotSupportedException("This report file service cannot write binary files.");
}
