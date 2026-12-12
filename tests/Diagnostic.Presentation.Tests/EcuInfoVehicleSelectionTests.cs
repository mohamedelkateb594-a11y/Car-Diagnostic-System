using Contracts;
using Diagnostic.Presentation.ViewModels;
using VehicleData;

namespace Diagnostic.Presentation.Tests;

/// <summary>
/// Make / model / year / engine choice on the ECU screen, over a real VehicleDataService loaded from an invented
/// definition file (sample_unverified source). Nothing here is real vehicle data.
/// </summary>
public sealed class EcuInfoVehicleSelectionTests : IDisposable
{
    private const string Fixture = """
        {
          "meta": { "format_version": 1, "data_version": 7, "generated_at": "2026-12-02T00:00:00Z" },
          "sources": [
            { "key": "test-sample", "name": "Invented test data", "license": "none (test only)", "retrieved_at": "2026-11-30", "verification": "sample_unverified", "notes": "not real" },
            { "key": "test-std", "name": "Test standard", "url": "https://example.invalid", "license": "facts only", "license_url": "https://example.invalid/l", "retrieved_at": "2026-11-29T10:00:00", "verification": "standard" }
          ],
          "manufacturers": [
            { "name": "TestMake", "country": "XX", "source": "test-sample", "models": [
              { "name": "Alpha", "generation": "G1", "source": "test-sample", "variants": [
                { "year_from": 2016, "year_to": 2020, "engine_code": "T15", "market": "EU", "source": "test-sample",
                  "ecus": [ { "name": "Test engine ECU", "protocol": "UDS CAN", "tx_id": "7E0", "rx_id": "7E8", "source": "test-sample" } ] }
              ] }
            ] },
            { "name": "OtherMake", "country": "XX", "source": "test-sample", "models": [
              { "name": "Beta", "generation": "G1", "source": "test-sample", "variants": [
                { "year_from": 2010, "year_to": 2012, "engine_code": "O20", "market": "EU", "source": "test-sample" }
              ] }
            ] }
          ],
          "generic_ecus": [ { "name": "Generic OBD-II", "protocol": "OBD-II CAN", "tx_id": "7DF", "rx_id": "7E8", "source": "test-std" } ],
          "dtcs": [],
          "pids": [],
          "dids": [],
          "services": []
        }
        """;

    // Valid, but lists no vehicle at all.
    private const string NoVehicles =
        "{ \"meta\": {\"format_version\": 1, \"data_version\": 1}, "
        + "\"sources\": [ {\"key\": \"s1\", \"name\": \"invented test source\", \"license\": \"test-only\", "
        + "\"verification\": \"standard\"} ] }";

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

    private (VehicleDataService Service, VehicleDataLoadStatus Status) Definitions(string? json)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ecusel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);

        var path = Path.Combine(dir, "vehicle-definitions.json");
        if (json is not null)
        {
            File.WriteAllText(path, json);
        }

        var service = new VehicleDataService(path);
        var result = service.Load();
        return (service, VehicleDataLoadStatus.From(result, service.Reader is not null));
    }

    private static EcuInfoViewModel Create(Harness h, (VehicleDataService Service, VehicleDataLoadStatus Status) data)
        => new(h.Diagnostics, h.Session, data.Service, data.Status);

    private static EcuScanResult Responded(string id, string name)
        => new(id, name, EcuScanStatus.Responded, Array.Empty<DtcRecord>(), null);

    private static async Task<EcuInfoViewModel> LoadedAsync(Harness h, (VehicleDataService, VehicleDataLoadStatus) data)
    {
        var vm = Create(h, data);
        await vm.LoadSelectionCommand.ExecuteAsync();
        return vm;
    }

    [Fact]
    public async Task TheLists_AreLoadedFromTheDefinitionData_WithLoadingThenReady()
    {
        var h = new Harness();
        var vm = Create(h, Definitions(Fixture));
        var seen = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EcuInfoViewModel.SelectionStateKey))
            {
                seen.Add(vm.SelectionStateKey);
            }
        };

        Assert.True(vm.NeedsSelectionLoad);
        await vm.LoadSelectionCommand.ExecuteAsync();

        Assert.Equal(new[] { "SelState_Loading", "SelState_Ready" }, seen);
        Assert.Equal(SelectionLoadState.Ready, vm.SelectionLoad);
        Assert.True(vm.CanSelect);
        Assert.False(vm.NeedsSelectionLoad);
        Assert.Equal(
            new[] { "OtherMake", "TestMake" },
            vm.Makes.OrderBy(make => make, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Make_Model_Year_Engine_AreLinked_EachListFollowsTheChoiceAboveIt()
    {
        var h = new Harness();
        var vm = await LoadedAsync(h, Definitions(Fixture));

        await vm.SelectMakeAsync("TestMake");
        Assert.Equal(new[] { "Alpha" }, vm.Models.ToArray());
        Assert.Empty(vm.Years);

        await vm.SelectModelAsync("Alpha");
        Assert.Contains(2016, vm.Years);
        Assert.Contains(2019, vm.Years);
        Assert.DoesNotContain(2012, vm.Years);
        Assert.Empty(vm.Engines);

        await vm.SelectYearAsync(2019);
        Assert.Contains("T15", vm.Engines);
        Assert.DoesNotContain("O20", vm.Engines);
    }

    [Fact]
    public async Task ChangingTheMake_ClearsTheModelYearAndEngineBelowIt()
    {
        var h = new Harness();
        var vm = await LoadedAsync(h, Definitions(Fixture));
        await vm.SelectMakeAsync("TestMake");
        await vm.SelectModelAsync("Alpha");
        await vm.SelectYearAsync(2019);
        vm.SelectEngine("T15");

        await vm.SelectMakeAsync("OtherMake");

        Assert.Null(vm.SelectedModel);
        Assert.Null(vm.SelectedYear);
        Assert.Null(vm.SelectedEngine);
        Assert.Empty(vm.Years);
        Assert.Empty(vm.Engines);
        Assert.Equal(new[] { "Beta" }, vm.Models.ToArray());
    }

    [Fact]
    public async Task TheChosenVehicle_DrivesTheLookup_EvenWhenTheSessionHoldsAnother()
    {
        var h = new Harness();
        h.Session.SetVehicle(new VehicleIdentity(null, "NoSuchMake", "NoSuchModel", 2019, null, null));
        var vm = await LoadedAsync(h, Definitions(Fixture));
        await vm.SelectMakeAsync("TestMake");
        await vm.SelectModelAsync("Alpha");
        await vm.SelectYearAsync(2019);
        vm.SelectEngine("T15");

        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(DefinitionState.Matched, vm.DefinitionLookup);
        Assert.Equal("DefVehicleSrcManual", vm.DefinitionVehicleSourceKey);
        Assert.Contains("TestMake", vm.VariantText);
        Assert.Contains(vm.EcuDefinitions, row => row.DisplayName == "Test engine ECU");
    }

    [Fact]
    public async Task WithoutAChoice_TheSessionVehicleIsUsed_AndLabelledAsSuch()
    {
        var h = new Harness();
        h.Session.SetVehicle(new VehicleIdentity(null, "TestMake", "Alpha", 2019, "T15", null));
        var vm = await LoadedAsync(h, Definitions(Fixture));

        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(DefinitionState.Matched, vm.DefinitionLookup);
        Assert.Equal("DefVehicleSrcSession", vm.DefinitionVehicleSourceKey);
    }

    [Fact]
    public async Task UsingTheSessionVehicleAgain_DropsTheChoice_AndItsLists()
    {
        var h = new Harness();
        h.Session.SetVehicle(new VehicleIdentity(null, "TestMake", "Alpha", 2019, "T15", null));
        var vm = await LoadedAsync(h, Definitions(Fixture));
        await vm.SelectMakeAsync("OtherMake");
        await vm.SelectModelAsync("Beta");
        Assert.True(vm.UseSessionVehicleCommand.CanExecute(null));

        await vm.UseSessionVehicleCommand.ExecuteAsync();
        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Null(vm.SelectedMake);
        Assert.Null(vm.SelectedModel);
        Assert.Empty(vm.Models);
        Assert.Equal("DefVehicleSrcSession", vm.DefinitionVehicleSourceKey);
        Assert.Contains("TestMake", vm.VariantText);
    }

    [Fact]
    public async Task TheChosenVehicle_IsLinkedToTheEcuSelectedFromTheScan_ByNameOnly()
    {
        var h = new Harness();
        h.Session.SetScan(new[] { Responded("scan-1", "Test engine ECU") });
        var vm = await LoadedAsync(h, Definitions(Fixture));
        await vm.SelectMakeAsync("TestMake");
        await vm.SelectModelAsync("Alpha");
        await vm.SelectYearAsync(2019);

        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal("scan-1", vm.SelectedEcu?.EcuId);
        Assert.Equal("DefMatchYes", vm.EcuDefinitions.Single(row => row.DisplayName == "Test engine ECU").NameMatchKey);
        Assert.Equal("DefMatchNo", vm.EcuDefinitions.Single(row => row.DisplayName == "Generic OBD-II").NameMatchKey);
    }

    [Fact]
    public async Task AnyChangeOfTheChoice_DiscardsDefinitionsMatchedToTheEarlierOne()
    {
        var h = new Harness();
        var vm = await LoadedAsync(h, Definitions(Fixture));
        await vm.SelectMakeAsync("TestMake");
        await vm.SelectModelAsync("Alpha");
        await vm.LookupDefinitionsCommand.ExecuteAsync();
        Assert.Equal(DefinitionState.Matched, vm.DefinitionLookup);

        await vm.SelectYearAsync(2019);

        Assert.Equal(DefinitionState.NotLookedUp, vm.DefinitionLookup);
        Assert.Empty(vm.EcuDefinitions);
        Assert.Null(vm.DefinitionVehicleSourceKey);
    }

    [Fact]
    public async Task WithoutDefinitionData_TheListsAreUnavailable_WithTheReason_AndNothingIsListed()
    {
        var h = new Harness();
        var vm = Create(h, Definitions(null));

        await vm.LoadSelectionCommand.ExecuteAsync();

        Assert.Equal(SelectionLoadState.Unavailable, vm.SelectionLoad);
        Assert.Equal("SelState_Unavailable", vm.SelectionStateKey);
        Assert.Contains("DATA_NOT_LOADED", vm.SelectionDetail);
        Assert.True(vm.HasSelectionDetail);
        Assert.False(vm.CanSelect);
        Assert.Empty(vm.Makes);
    }

    [Fact]
    public async Task ADefinitionFileWithNoVehicles_GivesAnEmptyState_NotAnError()
    {
        var h = new Harness();
        var vm = Create(h, Definitions(NoVehicles));

        await vm.LoadSelectionCommand.ExecuteAsync();

        Assert.Equal(SelectionLoadState.Empty, vm.SelectionLoad);
        Assert.Empty(vm.Makes);
        Assert.False(vm.CanSelect);
    }
}
