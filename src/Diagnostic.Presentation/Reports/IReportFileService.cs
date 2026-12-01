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
}
