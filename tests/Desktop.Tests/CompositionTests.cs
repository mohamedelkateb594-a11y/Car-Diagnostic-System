using System.IO;
using Diagnostic.Desktop.Composition;
using Diagnostic.Desktop.Navigation;
using Diagnostic.Desktop.ViewModels;
using Diagnostic.Presentation;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using VehicleData;
using Xunit;

namespace Desktop.Tests;

public class CompositionTests
{
    // An invented, valid definition file with one make, model and variant: enough to prove the data reaches the
    // ECU screen's lists through the registered services.
    private const string OneVehicleSeed = """
        {
          "meta": { "format_version": 1, "data_version": 1 },
          "sources": [ { "key": "s1", "name": "invented test source", "license": "test-only", "verification": "sample_unverified", "notes": "not real" } ],
          "manufacturers": [
            { "name": "TestMake", "country": "XX", "source": "s1", "models": [
              { "name": "Alpha", "generation": "G1", "source": "s1", "variants": [
                { "year_from": 2016, "year_to": 2020, "engine_code": "T15", "market": "EU", "source": "s1" }
              ] }
            ] }
          ]
        }
        """;

    private static string NewTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "desktop-composition-" + Guid.NewGuid().ToString("N"));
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

    // Never touches the real per-user folder: the definition file lives in a temp folder and, unless a seed is
    // given, the seed does not exist (so the load reports DB_SEED_NOT_FOUND instead of inventing data).
    private static ServiceProvider BuildProvider(string? directory = null, string? seedFile = null)
    {
        directory ??= NewTempDirectory();
        var services = new ServiceCollection();
        services.AddDesktopServices(
            Path.Combine(directory, "user", "vehicle-definitions.json"),
            seedFile ?? Path.Combine(directory, "no-seed.json"));
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    [Fact]
    public async Task EveryRegisteredServiceCanBeResolved_AndTheBackendIsSimulated()
    {
        await using var provider = BuildProvider();

        var backend = provider.GetRequiredService<IDiagnosticBackend>();
        var main = provider.GetRequiredService<MainViewModel>();

        Assert.IsType<SimulatedBackend>(backend);
        Assert.Contains("Simulated", main.BackendName);
    }

    [Fact]
    public async Task EveryNavigationScreen_ResolvesToARealViewModel_NotAPlaceholder()
    {
        await using var provider = BuildProvider();
        _ = provider.GetRequiredService<MainViewModel>();
        var navigation = provider.GetRequiredService<INavigationService>();

        foreach (var key in new[] { "dashboard", "connection", "vehicle", "scan", "dtc", "livedata", "freezeframe", "ecuinfo", "reports" })
        {
            Assert.True(navigation.NavigateTo(key));
            Assert.IsNotType<PlaceholderViewModel>(navigation.Current);
        }
    }

    [Fact]
    public async Task AScreenKeepsItsInstance_SoResultsSurviveNavigation()
    {
        await using var provider = BuildProvider();
        _ = provider.GetRequiredService<MainViewModel>();
        var navigation = provider.GetRequiredService<INavigationService>();

        navigation.NavigateTo("scan");
        var first = navigation.Current;
        navigation.NavigateTo("dtc");
        navigation.NavigateTo("scan");

        Assert.Same(first, navigation.Current);
    }

    [Fact]
    public async Task AMissingSeed_IsReportedWithItsCode_NotHidden_AndTheEcuScreenStillResolves()
    {
        await using var provider = BuildProvider();

        var status = provider.GetRequiredService<VehicleDataLoadStatus>();
        var service = provider.GetRequiredService<VehicleDataService>();

        Assert.False(status.IsLoaded);
        Assert.Equal("DB_SEED_NOT_FOUND", status.ErrorCode);
        Assert.Null(service.Reader);
        Assert.NotNull(provider.GetRequiredService<EcuInfoViewModel>());
    }

    [Fact]
    public async Task AValidSeed_IsCopiedOnFirstRun_LoadedOnce_AndSharedByTheEcuScreen()
    {
        var dir = NewTempDirectory();
        try
        {
            var seed = Path.Combine(dir, "seed.json");
            File.WriteAllText(seed, OneVehicleSeed);

            await using var provider = BuildProvider(dir, seed);

            var status = provider.GetRequiredService<VehicleDataLoadStatus>();
            var service = provider.GetRequiredService<VehicleDataService>();

            Assert.True(status.IsLoaded);
            Assert.NotNull(service.Reader);
            Assert.True(File.Exists(Path.Combine(dir, "user", "vehicle-definitions.json")));
            Assert.Same(service, provider.GetRequiredService<VehicleDataService>());
            Assert.Same(service, provider.GetRequiredService<VehicleDataStartupResult>().Service);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task TheRegisteredEcuScreen_ListsTheMakesAndModelsOfTheLoadedDefinitionData()
    {
        var dir = NewTempDirectory();
        try
        {
            var seed = Path.Combine(dir, "seed.json");
            File.WriteAllText(seed, OneVehicleSeed);

            await using var provider = BuildProvider(dir, seed);
            var screen = provider.GetRequiredService<EcuInfoViewModel>();

            await screen.LoadSelectionCommand.ExecuteAsync();
            await screen.SelectMakeAsync("TestMake");

            Assert.Equal(SelectionLoadState.Ready, screen.SelectionLoad);
            Assert.Equal(new[] { "TestMake" }, screen.Makes.ToArray());
            Assert.Equal(new[] { "Alpha" }, screen.Models.ToArray());
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public async Task TheRegisteredEcuScreen_ReportsUnavailableLists_WhenTheDataDidNotLoad()
    {
        await using var provider = BuildProvider();
        var screen = provider.GetRequiredService<EcuInfoViewModel>();

        await screen.LoadSelectionCommand.ExecuteAsync();

        Assert.Equal(SelectionLoadState.Unavailable, screen.SelectionLoad);
        Assert.Empty(screen.Makes);
    }

    [Fact]
    public void TheShippedSeedFile_IsNextToTheApplication_AndLoadsThroughTheStartupPath()
    {
        var dir = NewTempDirectory();
        try
        {
            Assert.True(
                File.Exists(VehicleDataStartup.DefaultSeedPath()),
                "vehicle-definitions.json (the seed) was not copied next to the application.");

            var result = VehicleDataStartup.Load(Path.Combine(dir, "user", "vehicle-definitions.json"));

            Assert.True(result.Status.IsLoaded, result.Status.ErrorCode + ": " + result.Status.Message);
            Assert.NotNull(result.Service.Definitions);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }
}
