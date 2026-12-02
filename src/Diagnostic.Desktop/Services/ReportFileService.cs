using System.IO;
using System.Text;
using Diagnostic.Presentation.Reports;
using Microsoft.Win32;

namespace Diagnostic.Desktop.Services;

/// <summary>WPF implementation: a save dialog and a UTF-8 file write.</summary>
public sealed class ReportFileService : IReportFileService
{
    public string? PickSavePath(string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            FileName = suggestedFileName,
            DefaultExt = ".html",
            AddExtension = true,
            Filter = "HTML (*.html)|*.html",
            OverwritePrompt = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public void Write(string path, string content)
        => File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
}
