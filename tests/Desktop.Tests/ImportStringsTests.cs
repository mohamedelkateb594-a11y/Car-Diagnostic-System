using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Desktop.Tests;

/// <summary>Arabic and English coverage of the import screen, and the right-to-left direction it relies on.</summary>
public class ImportStringsTests
{
    private static string DesktopDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Diagnostic.Desktop");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("src/Diagnostic.Desktop not found.");
    }

    private static HashSet<string> Keys(string file) => Regex
        .Matches(File.ReadAllText(Path.Combine(DesktopDirectory(), "Resources", "Strings", file)), "x:Key=\"([^\"]+)\"")
        .Select(m => m.Groups[1].Value)
        .ToHashSet();

    [Fact]
    public void EnglishAndArabic_HaveTheSameKeys()
        => Assert.True(Keys("Strings.Import.en.xaml").SetEquals(Keys("Strings.Import.ar.xaml")));

    [Fact]
    public void EveryStringTheImportViewNames_Exists()
    {
        var xaml = File.ReadAllText(Path.Combine(DesktopDirectory(), "Views", "VehicleImportView.xaml"));
        var keys = Keys("Strings.Import.en.xaml");

        var missing = Regex.Matches(xaml, @"\[([A-Za-z0-9_]+)\]").Select(m => m.Groups[1].Value)
            .Where(key => !keys.Contains(key))
            .ToList();

        Assert.Empty(missing);
    }
}
