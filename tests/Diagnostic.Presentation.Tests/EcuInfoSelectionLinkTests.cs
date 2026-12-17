using System.Text;
using Contracts;
using Diagnostic.Presentation.ViewModels;
using VehicleData;

namespace Diagnostic.Presentation.Tests;

/// <summary>
/// The ECU Info screen driven by the Vehicle Selection screen's view model, over a real VehicleDataService loaded
/// from an invented definition file (sample_unverified sources). Nothing here is real vehicle data.
/// </summary>
public sealed class EcuInfoSelectionLinkTests : IDisposable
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

    private (VehicleSelectionViewModel Selection, EcuInfoViewModel Ecu) Create(Harness h, string? json)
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
        var status = VehicleDataLoadStatus.From(service.Load(), service.Reader is not null);
        var selection = new VehicleSelectionViewModel(
            new VehicleSelectionService(service), service, status, NoKeys, NoTable);
        var ecu = new EcuInfoViewModel(h.Diagnostics, h.Session, service, status, selection);
        return (selection, ecu);
    }

    private static async Task ChooseAsync(VehicleSelectionViewModel selection, string make, string model, int year, string? engine)
    {
        selection.SelectedMake = make;
        await selection.SettledAsync();
        selection.SelectedModel = model;
        await selection.SettledAsync();
        selection.SelectedYear = year;
        await selection.SettledAsync();
        selection.SelectedEngine = engine;
    }

    private static EcuScanResult Responded(string id, string name)
        => new(id, name, EcuScanStatus.Responded, Array.Empty<DtcRecord>(), null);

    // ---- loading / empty / error context ----

    [Fact]
    public async Task WhileTheListsLoad_TheContextIsLoading_ThenNone()
    {
        var h = new Harness();
        var (selection, ecu) = Create(h, Fixture);
        await selection.SettledAsync();
        var seen = new List<string>();
        ecu.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EcuInfoViewModel.SelectionContextKey))
            {
                seen.Add(ecu.SelectionContextKey);
            }
        };

        await selection.RefreshCommand.ExecuteAsync();

        Assert.Contains("EcuSelCtx_Loading", seen);
        Assert.Equal("EcuSelCtx_None", ecu.SelectionContextKey);
    }

    [Fact]
    public async Task WithoutDefinitionData_TheContextIsUnavailable_AndNothingIsListed()
    {
        var h = new Harness();
        var (selection, ecu) = Create(h, null);
        await selection.SettledAsync();

        Assert.Equal("EcuSelCtx_Unavailable", ecu.SelectionContextKey);
        Assert.Empty(selection.Makes);

        await ecu.LookupDefinitionsCommand.ExecuteAsync();
        Assert.Equal(DefinitionState.Unavailable, ecu.DefinitionLookup);
        Assert.Contains("DB_NOT_FOUND", ecu.DefinitionDetail);
    }

    [Fact]
    public async Task ADefinitionFileWithNoVehicles_GivesTheEmptyContext_NotAnError()
    {
        var h = new Harness();
        var (selection, ecu) = Create(h, NoVehicles);
        await selection.SettledAsync();

        Assert.Equal("EcuSelCtx_Empty", ecu.SelectionContextKey);
        Assert.False(ecu.HasSelectionError);
    }

    // ---- the chosen vehicle drives the lookup ----

    [Fact]
    public async Task TheVehicleChosenOnTheSelectionScreen_DrivesTheEcuLookup_AndIsLabelledAsSuch()
    {
        var h = new Harness();
        var (selection, ecu) = Create(h, Fixture);
        await selection.SettledAsync();
        await ChooseAsync(selection, "TestMake", "Alpha", 2019, "T15");

        Assert.Equal("EcuSelCtx_Chosen", ecu.SelectionContextKey);
        Assert.Equal("TestMake Alpha 2019 T15", ecu.ChosenVehicleText);

        await ecu.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(DefinitionState.Matched, ecu.DefinitionLookup);
        Assert.Equal(EcuInfoViewModel.SourceSelection, ecu.DefinitionVehicleSourceKey);
        Assert.Contains("TestMake", ecu.VariantText);
        Assert.Contains(ecu.EcuDefinitions, row => row.DisplayName == "Test engine ECU");
        Assert.True(ecu.ContainsSampleData);
        Assert.Equal(7, ecu.DefinitionDataVersion);
    }

    [Fact]
    public async Task TheChoiceWins_OverADifferentVehicleInTheSession()
    {
        var h = new Harness();
        h.Session.SetVehicle(new VehicleIdentity(null, "NoSuchMake", "NoSuchModel", 2019, null, null));
        var (selection, ecu) = Create(h, Fixture);
        await selection.SettledAsync();
        await ChooseAsync(selection, "TestMake", "Alpha", 2019, "T15");

        await ecu.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(DefinitionState.Matched, ecu.DefinitionLookup);
        Assert.Equal(EcuInfoViewModel.SourceSelection, ecu.DefinitionVehicleSourceKey);
    }

    [Fact]
    public async Task WithNothingChosen_TheSessionVehicleIsUsed_AndLabelledAsSuch()
    {
        var h = new Harness();
        h.Session.SetVehicle(new VehicleIdentity(null, "TestMake", "Alpha", 2019, "T15", null));
        var (selection, ecu) = Create(h, Fixture);
        await selection.SettledAsync();

        await ecu.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(DefinitionState.Matched, ecu.DefinitionLookup);
        Assert.Equal(EcuInfoViewModel.SourceSession, ecu.DefinitionVehicleSourceKey);
    }

    [Fact]
    public async Task AnyChangeOfTheChoice_DiscardsDefinitionsMatchedToTheEarlierOne()
    {
        var h = new Harness();
        var (selection, ecu) = Create(h, Fixture);
        await selection.SettledAsync();
        await ChooseAsync(selection, "TestMake", "Alpha", 2019, "T15");
        await ecu.LookupDefinitionsCommand.ExecuteAsync();
        Assert.Equal(DefinitionState.Matched, ecu.DefinitionLookup);

        selection.SelectedEngine = null;

        Assert.Equal(DefinitionState.NotLookedUp, ecu.DefinitionLookup);
        Assert.Empty(ecu.EcuDefinitions);
        Assert.Null(ecu.DefinitionVehicleSourceKey);
    }

    [Fact]
    public async Task TheChosenVehicle_IsLinkedToTheEcuSelectedFromTheScan_ByNameOnly()
    {
        var h = new Harness();
        h.Session.SetScan(new[] { Responded("scan-1", "Test engine ECU") });
        var (selection, ecu) = Create(h, Fixture);
        await selection.SettledAsync();
        await ChooseAsync(selection, "TestMake", "Alpha", 2019, null);

        await ecu.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal("scan-1", ecu.SelectedEcu?.EcuId);
        Assert.Equal("DefMatchYes", ecu.EcuDefinitions.Single(row => row.DisplayName == "Test engine ECU").NameMatchKey);
        Assert.Equal("DefMatchNo", ecu.EcuDefinitions.Single(row => row.DisplayName == "Generic OBD-II").NameMatchKey);
    }

    // ---- the VIN checked on the selection screen ----

    [Fact]
    public async Task AVinCheckedOnTheSelectionScreen_IsShownOnTheEcuScreen_WithoutInventingAVehicle()
    {
        var h = new Harness();
        var (selection, ecu) = Create(h, Fixture);
        await selection.SettledAsync();
        Assert.False(ecu.HasSelectionVin);

        selection.VinText = ValidVin;
        await selection.DecodeVinCommand.ExecuteAsync();

        Assert.True(ecu.HasSelectionVin);
        Assert.Equal("1M8", ecu.Selection?.VinWmi);
        Assert.Contains("2019", ecu.Selection?.VinYearsText);

        // The definition data has no row keyed by VIN, so the honest result is: no match.
        await ecu.LookupDefinitionsCommand.ExecuteAsync();
        Assert.Equal(EcuInfoViewModel.SourceSelectionVin, ecu.DefinitionVehicleSourceKey);
        Assert.Equal(DefinitionState.NoMatch, ecu.DefinitionLookup);
        Assert.Empty(ecu.EcuDefinitions);
    }

    [Fact]
    public async Task EditingTheVin_RemovesItFromTheEcuScreen_AndDiscardsTheLookup()
    {
        var h = new Harness();
        var (selection, ecu) = Create(h, Fixture);
        await selection.SettledAsync();
        selection.VinText = ValidVin;
        await selection.DecodeVinCommand.ExecuteAsync();
        await ecu.LookupDefinitionsCommand.ExecuteAsync();

        selection.VinText = ValidVin + "X";

        Assert.False(ecu.HasSelectionVin);
        Assert.Equal(DefinitionState.NotLookedUp, ecu.DefinitionLookup);
    }

    [Fact]
    public async Task TheChosenVehicleStillWins_WhenAVinIsAlsoChecked()
    {
        var h = new Harness();
        var (selection, ecu) = Create(h, Fixture);
        await selection.SettledAsync();
        await ChooseAsync(selection, "TestMake", "Alpha", 2019, "T15");
        selection.VinText = ValidVin;
        await selection.DecodeVinCommand.ExecuteAsync();

        await ecu.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(EcuInfoViewModel.SourceSelection, ecu.DefinitionVehicleSourceKey);
        Assert.Equal(DefinitionState.Matched, ecu.DefinitionLookup);
    }
}
