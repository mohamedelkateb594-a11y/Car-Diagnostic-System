using System.Windows.Input;
using Diagnostic.Presentation.Vehicles;
using Diagnostic.Presentation.ViewModels;
using VehicleData;

namespace Diagnostic.Presentation.Tests;

public class VehicleCatalogViewModelTests
{
    private static async Task<(VehicleCatalog Catalog, VehicleCatalogViewModel Vm)> LoadedAsync(TempFolder folder)
    {
        var catalog = VehicleTestData.NewCatalog(folder, VehicleTestData.SeedPath(), out _);
        var vm = new VehicleCatalogViewModel(catalog);
        await catalog.InitializeAsync();
        await vm.PendingRefresh;
        return (catalog, vm);
    }

    [Fact]
    public async Task BeforeStart_ShowsLoading_AndNoVehicles()
    {
        using var folder = new TempFolder();
        var catalog = VehicleTestData.NewCatalog(folder, VehicleTestData.SeedPath(), out _);

        var vm = new VehicleCatalogViewModel(catalog);
        await vm.PendingRefresh;

        Assert.True(vm.IsLoading);
        Assert.False(vm.IsLoaded);
        Assert.False(vm.IsUnavailable);
        Assert.Equal("CatLoading", vm.StatusKey);
        Assert.Empty(vm.Makes);
    }

    [Fact]
    public async Task AfterTheStartupLoad_ListsTheMakesOfTheRealSeed_SortedAndWithoutDuplicates()
    {
        using var folder = new TempFolder();
        var (_, vm) = await LoadedAsync(folder);

        Assert.True(vm.IsLoaded);
        Assert.False(vm.IsLoading);
        Assert.Equal("CatReady", vm.StatusKey);
        Assert.Null(vm.StatusDetail);
        Assert.False(vm.ShowSampleWarning);
        Assert.NotEqual(VehicleCatalogViewModel.Missing, vm.DataVersionText);
        Assert.NotEmpty(vm.Makes);
        Assert.Equal(vm.Makes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), vm.Makes);
        Assert.Equal(vm.Makes.Count, vm.Makes.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task ScreenCreatedAfterTheLoad_ShowsTheLoadedData()
    {
        using var folder = new TempFolder();
        var catalog = VehicleTestData.NewCatalog(folder, VehicleTestData.SeedPath(), out _);
        await catalog.InitializeAsync();

        var vm = new VehicleCatalogViewModel(catalog);
        await vm.PendingRefresh;

        Assert.True(vm.IsLoaded);
        Assert.NotEmpty(vm.Makes);
    }

    [Fact]
    public async Task ChoosingMakeModelAndVariant_FillsTheListsAndTheEcuDefinitions()
    {
        using var folder = new TempFolder();
        var (catalog, vm) = await LoadedAsync(folder);
        var all = await catalog.GetVariantsAsync(CancellationToken.None);
        var expected = all[0];

        vm.SelectedMake = vm.Makes.First(m => string.Equals(m, expected.Make, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Models, m => string.Equals(m, expected.Model, StringComparison.OrdinalIgnoreCase));

        vm.SelectedModel = vm.Models.First(m => string.Equals(m, expected.Model, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Variants, v => v.DefinitionId == expected.DefinitionId);

        vm.SelectedVariant = vm.Variants.First(v => v.DefinitionId == expected.DefinitionId);
        await vm.PendingEcuLoad;

        var ecus = await catalog.GetEcusAsync(expected.DefinitionId, CancellationToken.None);
        Assert.Equal(ecus.Count, vm.Ecus.Count);
        Assert.Equal(ecus.Count == 0 ? "CatEcuNone" : null, vm.EcusStatusKey);
        Assert.Null(vm.EcusDetail);
        Assert.StartsWith("CatVerification_", vm.SelectedVerificationKey);
        Assert.NotEqual(VehicleCatalogViewModel.Missing, vm.SelectedSourceText);
        Assert.All(vm.Ecus, e => Assert.StartsWith("CatSupport_", e.ApplicabilityKey));
    }

    [Fact]
    public async Task ChangingTheMake_ClearsTheModelVariantAndEcus()
    {
        using var folder = new TempFolder();
        var (catalog, vm) = await LoadedAsync(folder);
        var first = (await catalog.GetVariantsAsync(CancellationToken.None))[0];
        vm.SelectedMake = vm.Makes.First(m => string.Equals(m, first.Make, StringComparison.OrdinalIgnoreCase));
        vm.SelectedModel = vm.Models.First(m => string.Equals(m, first.Model, StringComparison.OrdinalIgnoreCase));
        vm.SelectedVariant = vm.Variants.First(v => v.DefinitionId == first.DefinitionId);
        await vm.PendingEcuLoad;

        vm.SelectedMake = null;
        await vm.PendingEcuLoad;

        Assert.Null(vm.SelectedModel);
        Assert.Null(vm.SelectedVariant);
        Assert.Empty(vm.Models);
        Assert.Empty(vm.Variants);
        Assert.Empty(vm.Ecus);
        Assert.Null(vm.EcusStatusKey);
        Assert.Equal(VehicleCatalogViewModel.Missing, vm.SelectedYearsText);
        Assert.Null(vm.SelectedVerificationKey);
    }

    [Fact]
    public async Task WhenTheSeedIsMissing_ShowsTheErrorAndOffersRetry_ThenRecovers()
    {
        using var folder = new TempFolder();
        var seed = folder.File("late-seed.json");
        var catalog = VehicleTestData.NewCatalog(folder, seed, out _);
        var vm = new VehicleCatalogViewModel(catalog);

        await catalog.InitializeAsync();
        await vm.PendingRefresh;

        Assert.True(vm.IsUnavailable);
        Assert.False(vm.IsLoaded);
        Assert.Equal("CatUnavailable", vm.StatusKey);
        Assert.Contains("DB_SEED_NOT_FOUND", vm.StatusDetail);
        Assert.Empty(vm.Makes);
        Assert.True(((ICommand)vm.RetryCommand).CanExecute(null));

        File.Copy(VehicleTestData.SeedPath(), seed);
        await catalog.InitializeAsync();
        await vm.PendingRefresh;

        Assert.True(vm.IsLoaded);
        Assert.Equal("CatReady", vm.StatusKey);
        Assert.Null(vm.StatusDetail);
        Assert.NotEmpty(vm.Makes);
        Assert.False(((ICommand)vm.RetryCommand).CanExecute(null));
    }

    [Fact]
    public async Task WhenTheUserFileIsDamaged_ShowsTheErrorInsteadOfEmptyLists()
    {
        using var folder = new TempFolder();
        var catalog = VehicleTestData.NewCatalog(folder, VehicleTestData.SeedPath(), out var userFile);
        Directory.CreateDirectory(Path.GetDirectoryName(userFile)!);
        File.WriteAllText(userFile, "damaged");
        var vm = new VehicleCatalogViewModel(catalog);

        await catalog.InitializeAsync();
        await vm.PendingRefresh;

        Assert.True(vm.IsUnavailable);
        Assert.Equal("CatUnavailable", vm.StatusKey);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusDetail));
        Assert.Empty(vm.Makes);
    }

    [Fact]
    public async Task EveryResourceKeyTheViewModelCanProduce_ExistsInBothLanguageFiles()
    {
        using var folder = new TempFolder();
        var (catalog, vm) = await LoadedAsync(folder);
        var keys = new HashSet<string> { vm.StatusKey, "CatLoading", "CatReady", "CatEmpty", "CatUnavailable", "CatEcuLoading", "CatEcuNone", "CatEcuFailed" };
        foreach (var variant in await catalog.GetVariantsAsync(CancellationToken.None))
        {
            keys.Add("CatVerification_" + variant.Verification);
            foreach (var ecu in await catalog.GetEcusAsync(variant.DefinitionId, CancellationToken.None))
            {
                keys.Add("CatSupport_" + ecu.Applicability);
            }
        }

        foreach (var level in Enum.GetValues<VerificationLevel>())
        {
            keys.Add("CatVerification_" + level);
        }

        foreach (var level in Enum.GetValues<Contracts.SupportLevel>())
        {
            keys.Add("CatSupport_" + level);
        }

        foreach (var file in new[] { "Strings.en.xaml", "Strings.ar.xaml" })
        {
            var text = File.ReadAllText(StringsFile(file));
            foreach (var key in keys)
            {
                Assert.True(text.Contains("x:Key=\"" + key + "\"", StringComparison.Ordinal), file + " is missing " + key);
            }
        }
    }

    private static string StringsFile(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Diagnostic.Desktop", "Resources", "Strings", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException(name);
    }
}
