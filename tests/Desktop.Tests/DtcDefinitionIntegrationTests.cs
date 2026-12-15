using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Diagnostic.Core;
using Diagnostic.Desktop.Composition;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using VehicleData;
using Xunit;
using DtcDefinition = Diagnostic.Core.DtcDefinition;

namespace Desktop.Tests;

/// <summary>
/// Trouble code descriptions over the REAL shipped definition data (Developer B) and the real service registrations:
/// the adapter's rules, the registration, and the DTC screen's rows after a simulated scan.
/// </summary>
public class DtcDefinitionIntegrationTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    // Invented rows to prove the source rule: only cross-checked or better, generic only.
    // The loader requires url, retrieved_at and notes for a cross_checked source (documented claims must be
    // traceable), so s-cc carries all three; without "notes" the whole file is rejected and nothing loads.
    private const string RuleData = """
        {
          "meta": { "format_version": 1, "data_version": 1, "generated_at": "2026-12-02T00:00:00Z" },
          "sources": [
            { "key": "s-cc", "name": "Cross-checked test source", "url": "https://example.invalid", "license": "test only", "license_url": "https://example.invalid/l", "retrieved_at": "2026-11-29T10:00:00", "verification": "cross_checked", "notes": "invented test source, not real data" },
            { "key": "s-std", "name": "Standard test source", "url": "https://example.invalid", "license": "test only", "license_url": "https://example.invalid/l", "retrieved_at": "2026-11-29T10:00:00", "verification": "standard" },
            { "key": "s-sample", "name": "Sample test source", "license": "none (test only)", "retrieved_at": "2026-11-30", "verification": "sample_unverified", "notes": "not real" }
          ],
          "manufacturers": [],
          "generic_ecus": [],
          "dtcs": [
            { "code": "P0100", "description": "Invented description one", "source": "s-cc" },
            { "code": "P0101", "description": "Invented description two", "source": "s-std" },
            { "code": "P0102", "description": "Invented description three", "source": "s-sample" },
            { "code": "P0103", "description": "Invented OEM wording", "source": "s-cc", "is_generic": false }
          ],
          "pids": [],
          "dids": [],
          "services": []
        }
        """;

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

    private static string NewTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dtc-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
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

    private static ServiceProvider BuildProvider(string dir, string seedPath)
    {
        var services = new ServiceCollection();
        services.AddDesktopServices(Path.Combine(dir, "user", "vehicle-definitions.json"), seedPath);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static async Task<DtcViewModel> ConnectScanAndReadDtcsAsync(ServiceProvider provider)
    {
        var connection = provider.GetRequiredService<ConnectionViewModel>();
        await connection.DiscoverCommand.ExecuteAsync();
        connection.SelectedDevice = connection.Devices[0];
        await connection.ConnectCommand.ExecuteAsync();
        Assert.True(provider.GetRequiredService<Diagnostic.Presentation.AppSession>().IsActive);

        await provider.GetRequiredService<ScanViewModel>().RunCommand.ExecuteAsync();
        var dtc = provider.GetRequiredService<DtcViewModel>();
        await dtc.ReadCommand.ExecuteAsync();
        return dtc;
    }

    // ---- the adapter over the real shipped data ----

    [Fact]
    public async Task TheShippedData_DescribesAKnownGenericCode_WithItsDataSource()
    {
        var dir = NewTempDirectory();
        try
        {
            var startup = VehicleDataStartup.Load(Path.Combine(dir, "user", "vehicle-definitions.json"));
            Assert.True(startup.Status.IsLoaded, startup.Status.ErrorCode + ": " + startup.Status.Message);
            var adapter = new VehicleDataDtcDefinitionSource(startup.Service);

            var misfire = await adapter.FindGenericAsync("P0300", CancellationToken.None);
            var lean = await adapter.FindGenericAsync("p0171", CancellationToken.None);

            Assert.NotNull(misfire);
            Assert.Equal("Random/multiple cylinder misfire detected", misfire.Description);
            Assert.Equal("dtc-p0300", misfire.SourceId);
            Assert.NotNull(lean);
            Assert.Equal("System too lean (bank 1)", lean.Description);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Theory]
    [InlineData("P0999")] // well-formed but not in the data
    [InlineData("B0001")] // in the data, but flagged manufacturer-specific (is_generic false)
    [InlineData("C0035")] // same
    [InlineData("XYZ")] // malformed
    [InlineData("")]
    public async Task ACodeWithoutAConfirmedGenericDefinition_GetsNoDescription(string code)
    {
        var dir = NewTempDirectory();
        try
        {
            var startup = VehicleDataStartup.Load(Path.Combine(dir, "user", "vehicle-definitions.json"));
            var adapter = new VehicleDataDtcDefinitionSource(startup.Service);

            Assert.Null(await adapter.FindGenericAsync(code, CancellationToken.None));
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task WhenTheDefinitionDataDidNotLoad_NothingIsDescribed()
    {
        var dir = NewTempDirectory();
        try
        {
            var startup = VehicleDataStartup.Load(
                Path.Combine(dir, "user", "vehicle-definitions.json"), Path.Combine(dir, "no-seed.json"));
            Assert.False(startup.Status.IsLoaded);
            var adapter = new VehicleDataDtcDefinitionSource(startup.Service);

            Assert.Null(await adapter.FindGenericAsync("P0300", CancellationToken.None));
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task OnlyGenericCodesFromCrossCheckedOrBetterSources_AreDescribed()
    {
        var dir = NewTempDirectory();
        try
        {
            var seed = Path.Combine(dir, "seed.json");
            File.WriteAllText(seed, RuleData);
            var startup = VehicleDataStartup.Load(Path.Combine(dir, "user", "vehicle-definitions.json"), seed);
            Assert.True(startup.Status.IsLoaded, startup.Status.ErrorCode + ": " + startup.Status.Message);
            var adapter = new VehicleDataDtcDefinitionSource(startup.Service);

            var confirmed = await adapter.FindGenericAsync("P0100", CancellationToken.None);
            Assert.NotNull(confirmed);
            Assert.Equal("Invented description one", confirmed.Description);
            Assert.Equal("s-cc", confirmed.SourceId);

            Assert.Null(await adapter.FindGenericAsync("P0101", CancellationToken.None)); // standard only
            Assert.Null(await adapter.FindGenericAsync("P0102", CancellationToken.None)); // sample, unverified
            Assert.Null(await adapter.FindGenericAsync("P0103", CancellationToken.None)); // not generic
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    // ---- the registrations ----

    [Fact]
    public async Task TheRegisteredDiagnosticService_IsTheDescriptionService_OverTheVehicleDataSource()
    {
        var dir = NewTempDirectory();
        try
        {
            await using var provider = BuildProvider(dir, VehicleDataStartup.DefaultSeedPath());

            Assert.Single(provider.GetServices<IDtcDefinitionSource>());
            Assert.IsType<VehicleDataDtcDefinitionSource>(provider.GetRequiredService<IDtcDefinitionSource>());
            Assert.IsType<DtcDescribingDiagnosticService>(provider.GetRequiredService<Contracts.IDiagnosticService>());
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    // ---- the DTC screen, end to end over the simulated engine and the real shipped data ----

    [Fact]
    public async Task AfterASimulatedScan_TheDtcScreenShowsTheRealDescriptionsFromTheShippedData()
    {
        var dir = NewTempDirectory();
        try
        {
            await using var provider = BuildProvider(dir, VehicleDataStartup.DefaultSeedPath());

            var dtc = await ConnectScanAndReadDtcsAsync(provider);

            Assert.Equal(3, dtc.Rows.Count);

            var misfire = dtc.Rows.Single(row => row.Code == "P0300");
            Assert.Equal("Random/multiple cylinder misfire detected", misfire.Description);
            Assert.Equal("Audi TSB 01-16-60 (NHTSA) - P0300", misfire.SourceName);
            Assert.Equal("DefVerification_CrossChecked", misfire.SourceKey);

            var lean = dtc.Rows.Single(row => row.Code == "P0171");
            Assert.Equal("System too lean (bank 1)", lean.Description);

            // Every row either has a description with a source, or says there is no definition: never both, never neither.
            Assert.All(dtc.Rows, row =>
            {
                if (row.HasDescription)
                {
                    Assert.NotNull(row.SourceName);
                    Assert.Null(row.MissingKey);
                }
                else
                {
                    Assert.Equal("DtcNoDefinition", row.MissingKey);
                }
            });

            // The engine's own records carry the same description and the data source key.
            var record = dtc.Dtcs.Single(d => d.Code == "P0300");
            Assert.Equal("Random/multiple cylinder misfire detected", record.Description);
            Assert.Equal("dtc-p0300", record.SourceId);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task WithoutDefinitionData_TheDtcScreenShowsUnavailableDefinitions_NotInventedOnes()
    {
        var dir = NewTempDirectory();
        try
        {
            await using var provider = BuildProvider(dir, Path.Combine(dir, "no-seed.json"));

            var dtc = await ConnectScanAndReadDtcsAsync(provider);

            Assert.Equal(3, dtc.Rows.Count);
            Assert.All(dtc.Rows, row =>
            {
                Assert.False(row.HasDescription);
                Assert.Equal("DtcDefUnavailable", row.MissingKey);
            });
            Assert.All(dtc.Dtcs, d => Assert.Null(d.Description));
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    // ---- strings ----

    private static List<string> KeysIn(string language)
        => XDocument.Load(Path.Combine(RepoRoot(), "src", "Diagnostic.Desktop", "Resources", "Strings", $"Strings.{language}.xaml"))
            .Descendants()
            .Select(element => (string?)element.Attribute(Xaml + "Key"))
            .Where(key => key is not null)
            .Select(key => key!)
            .ToList();

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void EveryKeyTheDtcScreenUses_ExistsOnce_InBothLanguages(string language)
    {
        var viewXaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Diagnostic.Desktop", "Views", "DtcView.xaml"));
        var needed = new HashSet<string>(
            Regex.Matches(viewXaml, @"\[(\w+)\]").Select(match => match.Groups[1].Value));
        foreach (var key in new[] { "DtcNoDefinition", "DtcDefUnavailable", "DtcSrcEngine", "DefVerification_Unknown", "DtcNone" })
        {
            needed.Add(key);
        }

        foreach (var level in Enum.GetValues<VerificationLevel>())
        {
            needed.Add($"DefVerification_{level}");
        }

        var keys = KeysIn(language);
        var missing = needed.Where(key => !keys.Contains(key)).OrderBy(key => key).ToList();
        var duplicates = keys.GroupBy(key => key).Where(group => group.Count() > 1).Select(group => group.Key).ToList();

        Assert.True(missing.Count == 0, "Missing in Strings." + language + ".xaml: " + string.Join(", ", missing));
        Assert.True(duplicates.Count == 0, "Duplicate keys in Strings." + language + ".xaml: " + string.Join(", ", duplicates));
    }
}
