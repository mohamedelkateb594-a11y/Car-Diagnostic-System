using System.IO;
using System.Xml.Linq;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// The DTC rows and status line pick their text by key at run time, so the view's static keys do not cover them.
/// Every such key must exist exactly once in both languages, otherwise the screen would show a raw key.
/// </summary>
public class DtcClassificationStringsTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] DynamicKeys =
    {
        "DtcSys_P", "DtcSys_B", "DtcSys_C", "DtcSys_U", "DtcSys_Unknown",
        "DtcState_Stored", "DtcState_Pending", "DtcState_StoredPending", "DtcState_Unknown",
        "DtcColSystem", "DtcColState", "DtcStoredCount", "DtcPendingCount", "DtcNoSeverity",
        "DtcColFrame", "DtcFrameSaved", "DtcReadAllFrames", "DtcFramesDone", "DtcFramesPartial",
        "DtcClear", "DtcClearTitle", "DtcClearConfirm", "DtcClearCancelled", "DtcClearDone",
        "DtcClearDoneReadFailed", "DtcClearUnsupported",
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CarDiagnosticSystem.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir.FullName;
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void EveryClassificationKey_ExistsOnce_AndIsNotEmpty(string language)
    {
        var path = Path.Combine(RepoRoot(), "src", "Diagnostic.Desktop", "Resources", "Strings", $"Strings.{language}.xaml");
        var entries = XDocument.Load(path).Descendants()
            .Where(element => element.Attribute(Xaml + "Key") is not null)
            .Select(element => (Key: (string)element.Attribute(Xaml + "Key")!, Text: element.Value))
            .ToList();

        foreach (var key in DynamicKeys)
        {
            var matches = entries.Where(entry => entry.Key == key).ToList();
            Assert.True(matches.Count == 1, $"'{key}' appears {matches.Count} times in Strings.{language}.xaml");
            Assert.False(string.IsNullOrWhiteSpace(matches[0].Text), $"'{key}' is empty in Strings.{language}.xaml");
        }
    }
}
