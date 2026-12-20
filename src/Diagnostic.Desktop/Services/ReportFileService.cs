using System.IO;
using System.Text;
using Diagnostic.Presentation.Reports;
using Microsoft.Win32;

namespace Diagnostic.Desktop.Services;

/// <summary>WPF implementation: save dialogs, a UTF-8 file write and a binary file write (PDF).</summary>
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

    public string? PickPdfSavePath(string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            FileName = suggestedFileName,
            DefaultExt = ".pdf",
            AddExtension = true,
            Filter = "PDF (*.pdf)|*.pdf",
            OverwritePrompt = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public void Write(string path, string content)
        => File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    public void WriteBytes(string path, byte[] content)
        => File.WriteAllBytes(path, content);
}
