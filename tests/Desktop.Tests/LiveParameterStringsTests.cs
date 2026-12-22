using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Desktop.Tests;

public class LiveParameterStringsTests
{
    private static string DesktopDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CarDiagnosticSystem.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "src", "Diagnostic.Desktop");
    }

    private static HashSet<string> Keys(string language)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var path = Path.Combine(DesktopDirectory(), "Resources", "Strings", $"Strings.LiveParams.{language}.xaml");
        return XDocument.Load(path).Root!.Elements()
            .Select(element => (string?)element.Attribute(x + "Key"))
            .OfType<string>()
            .ToHashSet();
    }

    [Fact]
    public void ThePickerStrings_ExistInBothLanguages()
    {
        var xaml = File.ReadAllText(Path.Combine(DesktopDirectory(), "Views", "LiveParameterPicker.xaml"));
        var used = Regex.Matches(xaml, @"\[([A-Za-z0-9_]+)\]").Select(match => match.Groups[1].Value).ToHashSet();

        Assert.NotEmpty(used);
        Assert.True(used.SetEquals(Keys("en")));
        Assert.True(used.SetEquals(Keys("ar")));
    }
}
