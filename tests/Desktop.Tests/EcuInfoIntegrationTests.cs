using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Contracts;
using Diagnostic.Desktop.Composition;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using VehicleData;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// The ECU Info screen wired through the real service registrations to the Vehicle Selection screen and the real
/// shipped definition data, plus guards against duplicate registrations and duplicate / missing string keys.
/// </summary>
public class EcuInfoIntegrationTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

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

    private static string StringsFile(string language)
        => Path.Combine(RepoRoot(), "src", "Diagnostic.Desktop", "Resources", "Strings", $"Strings.{language}.xaml");

    private static List<string> KeysIn(string language)
        => XDocument.Load(StringsFile(language))
            .Descendants()
            .Select(element => (string?)element.Attribute(Xaml + "Key"))
            .Where(key => key is not null)
            .Select(key => key!)
            .ToList();

    private static (ServiceProvider Provider, string Directory) BuildProviderWithTheShippedSeed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ecu-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var services = new ServiceCollection();
        services.AddDesktopServices(Path.Combine(dir, "user", "vehicle-definitions.json"), VehicleDataStartup.DefaultSeedPath());
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        return (provider, dir);
    }

    private static void DeleteQuietly(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task VehicleSelectionService_IsRegisteredExactlyOnce_AndEcuInfoSharesTheSelectionScreen()
    {
        var (provider, dir) = BuildProviderWithTheShippedSeed();
        try
        {
            await using (provider)
            {
                Assert.Single(provider.GetServices<VehicleSelectionService>());
                Assert.Single(provider.GetServices<VehicleDataService>());

                var ecu = provider.GetRequiredService<EcuInfoViewModel>();
                Assert.NotNull(ecu.Selection);
                Assert.Same(provider.GetRequiredService<VehicleSelectionViewModel>(), ecu.Selection);
            }
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task AVehicleChosenOnTheSelectionScreen_ReachesTheEcuLookup_OverTheRealShippedData()
    {
        var (provider, dir) = BuildProviderWithTheShippedSeed();
        try
        {
            await using (provider)
            {
                var selection = provider.GetRequiredService<VehicleSelectionViewModel>();
                var ecu = provider.GetRequiredService<EcuInfoViewModel>();
                var data = provider.GetRequiredService<VehicleDataService>();

                await selection.SettledAsync();
                Assert.True(selection.HasData, selection.DataDetail);
                Assert.NotEmpty(selection.Makes);
                Assert.Equal("EcuSelCtx_None", ecu.SelectionContextKey);

                selection.SelectedMake = selection.Makes[0];
                await selection.SettledAsync();
                Assert.NotEmpty(selection.Models);
                selection.SelectedModel = selection.Models[0];
                await selection.SettledAsync();

                Assert.Equal("EcuSelCtx_Chosen", ecu.SelectionContextKey);
                Assert.Contains(selection.SelectedMake!, ecu.ChosenVehicleText);

                await ecu.LookupDefinitionsCommand.ExecuteAsync();

                Assert.Equal(EcuInfoViewModel.SourceSelection, ecu.DefinitionVehicleSourceKey);
                Assert.Contains(
                    ecu.DefinitionLookup,
                    new[] { DefinitionState.Matched, DefinitionState.NoMatch, DefinitionState.Ambiguous });
                Assert.Equal(data.Definitions!.DataVersion, ecu.DefinitionDataVersion);
                Assert.Equal(data.Definitions.ContainsSampleData, ecu.ContainsSampleData);
                if (ecu.DefinitionLookup == DefinitionState.Matched)
                {
                    Assert.Contains(selection.SelectedMake!, ecu.VariantText);
                }
            }
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void NoStringKeyIsDefinedTwice(string language)
    {
        var duplicates = KeysIn(language)
            .GroupBy(key => key)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();

        Assert.True(duplicates.Count == 0, "Duplicate keys in Strings." + language + ".xaml: " + string.Join(", ", duplicates));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void EveryKeyTheEcuScreenUses_ExistsInBothLanguages(string language)
    {
        var viewXaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Diagnostic.Desktop", "Views", "EcuInfoView.xaml"));
        var needed = new HashSet<string>(
            Regex.Matches(viewXaml, @"\[(\w+)\]").Select(match => match.Groups[1].Value));

        // Keys the view model produces in code and the view resolves at run time.
        foreach (var field in Enum.GetValues<EcuInfoField>()) needed.Add($"EcuField_{field}");
        foreach (var status in Enum.GetValues<OperationStatus>()) needed.Add($"OpStatus_{status}");
        foreach (var level in Enum.GetValues<SupportLevel>()) needed.Add($"DefSupport_{level}");
        foreach (var level in Enum.GetValues<VerificationLevel>()) needed.Add($"DefVerification_{level}");
        foreach (var state in Enum.GetValues<DefinitionState>()) needed.Add($"DefState_{state}");
        foreach (var key in new[]
        {
            "EcuSrcLive", "EcuSrcLiveSimulated", "DefVerification_Unknown",
            "DefMatchYes", "DefMatchNo", "DefMatchNoEcu",
            "EcuSelCtx_Loading", "EcuSelCtx_Unavailable", "EcuSelCtx_Empty", "EcuSelCtx_Chosen", "EcuSelCtx_None",
            EcuInfoViewModel.SourceSelection, EcuInfoViewModel.SourceSession, EcuInfoViewModel.SourceSelectionVin,
        })
        {
            needed.Add(key);
        }

        // Keys of the selection screen's own status, shown on this screen through SelectionErrorKey.
        foreach (var key in VehicleSelectionViewModel.LocalizationKeys)
        {
            needed.Add(key);
        }

        var present = new HashSet<string>(KeysIn(language));
        var missing = needed.Where(key => !present.Contains(key)).OrderBy(key => key).ToList();

        Assert.True(missing.Count == 0, "Missing in Strings." + language + ".xaml: " + string.Join(", ", missing));
    }
}
