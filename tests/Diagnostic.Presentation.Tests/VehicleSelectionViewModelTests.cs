using System.Text;
using Contracts;
using Diagnostic.Presentation.ViewModels;
using VehicleData;

namespace Diagnostic.Presentation.Tests;

public sealed class VehicleSelectionViewModelTests : IDisposable
{
    // Invented rows only (source verification sample_unverified). Not real vehicle data.
    private const string Fixture = """
        {
          "meta": { "format_version": 1, "data_version": 7, "generated_at": "2026-12-02T00:00:00Z" },
          "sources": [
            { "key": "test-sample", "name": "Invented test data", "license": "none (test only)", "retrieved_at": "2026-11-30", "verification": "sample_unverified", "notes": "not real" }
          ],
          "manufacturers": [
            { "name": "TestMake", "country": "XX", "source": "test-sample", "models": [
              { "name": "Alpha", "generation": "G1", "source": "test-sample", "variants": [
                { "year_from": 2016, "year_to": 2020, "engine_code": "T15", "market": "EU", "source": "test-sample" },
                { "year_from": 2018, "year_to": null, "engine_code": null, "source": "test-sample" }
              ] }
            ] }
          ],
          "generic_ecus": [],
          "dtcs": [],
          "pids": [],
          "dids": [],
          "services": []
        }
        """;

    // Invented TEST DATA (example.invalid, "Test Maker"), not a real manufacturer.
    private const string WmiJson = """
        {"format_version":1,"data_version":1,
        "sources":[{"key":"test-src","title":"Invented","url":"https://example.invalid/wmi","license":"test only","verification":"sample_unverified","use":"data","reviewed_on":"2026-12-12"}],
        "wmi":[{"wmi":"1M8","manufacturer":"Test Maker","source":"test-src","retrieved_at_unused":"x","retrieved_on":"2026-12-12"}]}
        """;

    private const string ValidVin = "1M8GDM9AXKP042788";

    private static readonly UpdateTrustStatus NoKeys = new(false, 0, null, null);
    private static readonly VinTableStatus NoTable = VinTableStatus.Failed("WMI_NOT_FOUND", "test");

    private readonly List<string> _dirs = new();

    public void Dispose()
    {
        foreach (var dir in _dirs)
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
    }

    private string NewDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vehsel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }

    private VehicleSelectionViewModel Create(
        string? json,
        WmiRegistry? wmi = null,
        UpdateTrustStatus? trust = null,
        VinTableStatus? table = null)
    {
        var path = Path.Combine(NewDirectory(), "vehicle-definitions.json");
        if (json is not null)
        {
            File.WriteAllText(path, json);
        }

        var service = new VehicleDataService(path);
        var result = service.Load();
        var status = VehicleDataLoadStatus.From(result, service.Reader is not null);
        return new VehicleSelectionViewModel(
            new VehicleSelectionService(service, wmi), service, status, trust ?? NoKeys, table ?? NoTable);
    }

    // Uses the real seed file of the repository (generic trouble code definitions).
    private VehicleSelectionViewModel CreateWithSeed()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CarDiagnosticSystem.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var seed = Path.Combine(dir.FullName, "data", "vehicle-definitions", "sources", "seed_data.json");

        var service = new VehicleDataService(Path.Combine(NewDirectory(), "vehicle-definitions.json"));
        var result = service.LoadOrSeed(seed);
        var status = VehicleDataLoadStatus.From(result, service.Reader is not null);
        return new VehicleSelectionViewModel(new VehicleSelectionService(service), service, status, NoKeys, NoTable);
    }

    // ---- picker ----

    [Fact]
    public async Task TheMakeListIsLoadedAtStart_AndTheDataStatusIsShown()
    {
        var vm = Create(Fixture);
        await vm.SettledAsync();

        Assert.Equal(new[] { "TestMake" }, vm.Makes.ToArray());
        Assert.True(vm.HasData);
        Assert.Null(vm.DataStatusKey);
        Assert.True(vm.ContainsSampleData);
        Assert.Equal(7, vm.DefinitionDataVersion);
    }

    [Fact]
    public async Task SelectingMakeModelAndYear_FillsEachNextListFromTheService()
    {
        var vm = Create(Fixture);
        await vm.SettledAsync();

        vm.SelectedMake = "TestMake";
        await vm.SettledAsync();
        Assert.Equal(new[] { "Alpha" }, vm.Models.ToArray());

        vm.SelectedModel = "Alpha";
        await vm.SettledAsync();
        Assert.Contains(2016, vm.Years);
        Assert.Contains(2019, vm.Years);
        Assert.True(vm.Years.Max() > 2020, "a variant with no end year is still listed after 2020");

        vm.SelectedYear = 2019;
        await vm.SettledAsync();
        Assert.Equal(new[] { "T15" }, vm.Engines.ToArray());
    }

    [Fact]
    public async Task ChangingAnEarlierChoice_ClearsTheLaterOnes()
    {
        var vm = Create(Fixture);
        await vm.SettledAsync();
        vm.SelectedMake = "TestMake";
        await vm.SettledAsync();
        vm.SelectedModel = "Alpha";
        await vm.SettledAsync();
        vm.SelectedYear = 2019;
        await vm.SettledAsync();

        vm.SelectedMake = null;

        Assert.Empty(vm.Models);
        Assert.Empty(vm.Years);
        Assert.Empty(vm.Engines);
        Assert.Null(vm.SelectedModel);
        Assert.Null(vm.SelectedYear);
        Assert.Null(vm.SelectedEngine);
    }

    [Fact]
    public async Task Search_ShowsTheMatchingDefinitions_WithTheirSourceAndVerification()
    {
        var vm = Create(Fixture);
        await vm.SettledAsync();
        Assert.False(vm.SearchVehiclesCommand.CanExecute(null));

        vm.SelectedMake = "TestMake";
        await vm.SettledAsync();
        vm.SelectedModel = "Alpha";
        await vm.SettledAsync();
        vm.SelectedYear = 2019;
        await vm.SettledAsync();
        Assert.True(vm.SearchVehiclesCommand.CanExecute(null));

        await vm.SearchVehiclesCommand.ExecuteAsync();

        Assert.Equal(2, vm.Matches.Count);
        Assert.All(vm.Matches, row =>
        {
            Assert.Contains("TestMake Alpha", row.Text);
            Assert.Equal("Invented test data", row.SourceName);
            Assert.Equal("DefVerification_SampleUnverified", row.VerificationKey);
        });
        Assert.False(vm.HasNoMatch);
    }

    [Fact]
    public async Task ASearchWithNoMatch_SaysSo_AndShowsNothing()
    {
        var vm = Create(Fixture);
        await vm.SettledAsync();
        vm.SelectedMake = "TestMake";
        await vm.SettledAsync();
        vm.SelectedYear = 1990;
        await vm.SettledAsync();

        await vm.SearchVehiclesCommand.ExecuteAsync();

        Assert.Empty(vm.Matches);
        Assert.True(vm.HasNoMatch);
    }

    [Fact]
    public async Task WithoutDefinitionData_NothingIsInvented_AndTheReasonIsShown()
    {
        var vm = Create(null);
        await vm.SettledAsync();

        Assert.False(vm.HasData);
        Assert.Equal("DefState_Unavailable", vm.DataStatusKey);
        Assert.Contains("DB_NOT_FOUND", vm.DataDetail);
        Assert.Empty(vm.Makes);
        Assert.False(vm.SearchVehiclesCommand.CanExecute(null));
    }

    // ---- VIN ----

    [Fact]
    public async Task AValidVin_ShowsYearCandidates_AndCheckDigit_ButNoManufacturerWithoutATable()
    {
        var vm = Create(null);
        await vm.SettledAsync();
        Assert.False(vm.DecodeVinCommand.CanExecute(null));

        vm.VinText = ValidVin;
        Assert.True(vm.DecodeVinCommand.CanExecute(null));
        await vm.DecodeVinCommand.ExecuteAsync();

        Assert.Equal("VinSel_Valid", vm.VinStateKey);
        Assert.True(vm.VinIsValid);
        Assert.Equal("1M8", vm.VinWmi);
        Assert.Contains("2019", vm.VinYearsText);
        Assert.Contains("1989", vm.VinYearsText);
        Assert.Equal("VinSel_CheckOk", vm.VinCheckDigitKey);
        Assert.Equal("VinSel_MfrNoTable", vm.VinManufacturerKey);
        Assert.Null(vm.VinManufacturerText);
    }

    [Fact]
    public async Task WithATable_AManufacturerIsNamedOnlyWhenARowExists()
    {
        var registry = WmiRegistry.Parse(Encoding.UTF8.GetBytes(WmiJson.Replace("\"retrieved_at_unused\":\"x\",", string.Empty)));
        var vm = Create(null, registry);
        await vm.SettledAsync();

        vm.VinText = ValidVin;
        await vm.DecodeVinCommand.ExecuteAsync();
        Assert.Equal("VinSel_MfrFound", vm.VinManufacturerKey);
        Assert.Equal("Test Maker", vm.VinManufacturerText);

        vm.VinText = "11111111111111111";
        await vm.DecodeVinCommand.ExecuteAsync();
        Assert.Equal("VinSel_MfrUnknown", vm.VinManufacturerKey);
        Assert.Null(vm.VinManufacturerText);
    }

    [Fact]
    public async Task AMalformedVin_IsReportedAsInvalid_AndEditingClearsTheResult()
    {
        var vm = Create(null);
        await vm.SettledAsync();

        vm.VinText = "TOO-SHORT";
        await vm.DecodeVinCommand.ExecuteAsync();

        Assert.Equal("VinSel_Invalid", vm.VinStateKey);
        Assert.True(vm.HasVinResult);
        Assert.False(vm.VinIsValid);
        Assert.Null(vm.VinYearsText);

        vm.VinText = "TOO-SHORT2";

        Assert.False(vm.HasVinResult);
    }

    [Fact]
    public async Task AWrongCheckDigit_IsAWarning_NotARejection()
    {
        var vm = Create(null);
        await vm.SettledAsync();

        vm.VinText = "1M8GDM9A1KP042788";
        await vm.DecodeVinCommand.ExecuteAsync();

        Assert.Equal("VinSel_Valid", vm.VinStateKey);
        Assert.Equal("VinSel_CheckMismatch", vm.VinCheckDigitKey);
    }

    // ---- trouble code search ----

    [Fact]
    public async Task TypingACodePrefix_ListsGenericDefinitions_FromTheRealSeed()
    {
        var vm = CreateWithSeed();
        await vm.SettledAsync();

        vm.DtcQuery = "p0300";

        Assert.Contains(vm.DtcResults, row => row.Code == "P0300");
        Assert.All(vm.DtcResults, row => Assert.False(string.IsNullOrWhiteSpace(row.SourceId)));
        Assert.Null(vm.DtcStateKey);
    }

    [Fact]
    public async Task ANoResultSearch_SaysSo_AndABlankQueryClearsTheList()
    {
        var vm = CreateWithSeed();
        await vm.SettledAsync();

        vm.DtcQuery = "zzzz-no-such-code";
        Assert.Empty(vm.DtcResults);
        Assert.Equal("SelDtc_NoResult", vm.DtcStateKey);

        vm.DtcQuery = "P0";
        Assert.NotEmpty(vm.DtcResults);

        vm.DtcQuery = " ";
        Assert.Empty(vm.DtcResults);
        Assert.Null(vm.DtcStateKey);
    }

    [Fact]
    public async Task WithoutData_TheDtcSearchReportsTheServiceCode()
    {
        var vm = Create(null);
        await vm.SettledAsync();

        vm.DtcQuery = "P0";

        Assert.Empty(vm.DtcResults);
        Assert.Equal("Sel_DATA_NOT_LOADED", vm.DtcStateKey);
    }

    // ---- update trust and VIN table status ----

    [Fact]
    public async Task TheTrustStatus_SaysWhetherUpdateKeysAreProvisioned()
    {
        Assert.Equal("SelTrust_None", Create(null).TrustStateKey);
        Assert.Equal("SelTrust_Provisioned", Create(null, trust: new UpdateTrustStatus(true, 2, null, null)).TrustStateKey);

        var failed = Create(null, trust: UpdateTrustStatus.Failed("TRUST_INVALID", "bad"));
        await failed.SettledAsync();
        Assert.Equal("SelTrust_Error", failed.TrustStateKey);
        Assert.Equal("TRUST_INVALID: bad", failed.TrustDetail);
    }

    [Fact]
    public void TheVinTableStatus_SaysWhenThereAreNoRows()
    {
        Assert.Equal("SelVinTable_NotLoaded", Create(null).VinTableStateKey);
        Assert.Equal("SelVinTable_NoRows", Create(null, table: new VinTableStatus(true, 4, 0, null, null)).VinTableStateKey);
        Assert.Equal("SelVinTable_Rows", Create(null, table: new VinTableStatus(true, 4, 12, null, null)).VinTableStateKey);
    }

    [Fact]
    public void EveryKeyTheScreenProducesInCode_IsDistinct()
    {
        var keys = VehicleSelectionViewModel.LocalizationKeys;

        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(Enum.GetValues<VerificationLevel>(), level => Assert.NotNull(level.ToString()));
    }
}
