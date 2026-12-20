using System.IO;
using System.Text;
using Diagnostic.Presentation.Services;
using Microsoft.Win32;

namespace Diagnostic.Desktop.Services;

/// <summary>WPF implementation: a CSV save dialog and a UTF-8 file write (with a byte order mark, so spreadsheets read Arabic names correctly).</summary>
public sealed class ExportFileService : IExportFileService
{
    public string? PickCsvSavePath(string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            FileName = suggestedFileName,
            DefaultExt = ".csv",
            AddExtension = true,
            Filter = "CSV (*.csv)|*.csv",
            OverwritePrompt = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public void WriteText(string path, string content)
        => File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
}
