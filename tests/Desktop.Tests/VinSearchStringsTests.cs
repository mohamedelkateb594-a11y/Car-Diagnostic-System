using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Diagnostic.Presentation.ViewModels;
using Xunit;

namespace Desktop.Tests;

public class VinSearchStringsTests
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

    private static HashSet<string> Keys(string fileName)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var root = XDocument.Load(Path.Combine(DesktopDirectory(), "Resources", "Strings", fileName)).Root;
        Assert.NotNull(root);
        return root.Elements()
            .Select(element => (string?)element.Attribute(x + "Key"))
            .OfType<string>()
            .ToHashSet();
    }

    [Fact]
    public void EnglishAndArabic_HaveTheSameKeys()
        => Assert.True(Keys("Strings.VinSearch.en.xaml").SetEquals(Keys("Strings.VinSearch.ar.xaml")));

    [Fact]
    public void EveryStringTheVinSearchUses_Exists()
    {
        var known = Keys("Strings.en.xaml");
        known.UnionWith(Keys("Strings.VinSearch.en.xaml"));
        var xaml = File.ReadAllText(Path.Combine(DesktopDirectory(), "Views", "VinSearchPanel.xaml"));

        var used = Regex.Matches(xaml, @"\[([A-Za-z0-9_]+)\]").Select(match => match.Groups[1].Value)
            .Concat(VehicleSelectionViewModel.VinSearchLocalizationKeys)
            .ToList();

        Assert.NotEmpty(used);
        Assert.Empty(used.Where(key => !known.Contains(key)));
    }
}
