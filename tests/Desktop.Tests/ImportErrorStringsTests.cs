using System.IO;
using Diagnostic.Presentation.ViewModels;
using Xunit;

namespace Desktop.Tests;

/// <summary>Every readable import error has an English and an Arabic string.</summary>
public class ImportErrorStringsTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void EveryErrorHint_HasAString(string language)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CarDiagnosticSystem.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var text = File.ReadAllText(Path.Combine(
            dir.FullName, "src", "Diagnostic.Desktop", "Resources", "Strings", $"Strings.Import.{language}.xaml"));

        Assert.All(
            VehicleImportViewModel.ErrorHintKeys,
            key => Assert.Contains($"x:Key=\"{key}\"", text));
    }
}
