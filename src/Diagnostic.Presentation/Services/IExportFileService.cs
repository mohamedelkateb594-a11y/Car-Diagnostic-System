namespace Diagnostic.Presentation.Services;

/// <summary>
/// Saves exported data (CSV) to disk. The view model never touches the file system or a dialog itself,
/// so it can be tested without WPF.
/// </summary>
public interface IExportFileService
{
    /// <summary>Asks the user where to save a CSV file. Returns null when the user cancels.</summary>
    string? PickCsvSavePath(string suggestedFileName);

    /// <summary>Writes the text. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> on failure.</summary>
    void WriteText(string path, string content);
}
