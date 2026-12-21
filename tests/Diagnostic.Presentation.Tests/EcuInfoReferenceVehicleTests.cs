using Contracts;
using Diagnostic.Presentation.ViewModels;
using VehicleData;

namespace Diagnostic.Presentation.Tests;

/// <summary>The reference vehicle drives ECU Info by itself: choose, change, remove, and what the screen says meanwhile.</summary>
public sealed class EcuInfoReferenceVehicleTests : IDisposable
{
    // Invented rows only (sample_unverified / standard). Not real vehicle data.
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
                  "ecus": [ { "name": "Alpha engine ECU", "protocol": "UDS CAN", "tx_id": "7E0", "rx_id": "7E8", "source": "test-sample" } ] }
              ] },
              { "name": "Beta", "generation": "G1", "source": "test-sample", "variants": [
                { "year_from": 2019, "year_to": null, "engine_code": "B20", "market": "EU", "source": "test-sample",
                  "ecus": [ { "name": "Beta body ECU", "protocol": "UDS CAN", "tx_id": "7A0", "rx_id": "7A8", "source": "test-sample" } ] }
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

    private static readonly VehicleIdentity AlphaCar = new(null, "TestMake", "Alpha", 2019, "T15", null);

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

    private (VehicleDataService Service, VehicleDataLoadStatus Status) Definitions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ecuinfo-ref-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);

        var path = Path.Combine(dir, "vehicle-definitions.json");
        File.WriteAllText(path, Fixture);
        var service = new VehicleDataService(path);
        var result = service.Load();
        return (service, VehicleDataLoadStatus.From(result, service.Reader is not null));
    }

    private static async Task<VehicleVariantInfo> VariantAsync(
        VehicleDataService service, string make, string model, int year, string engine)
    {
        var found = await service.Reader!.SearchAsync(make, model, year, engine, CancellationToken.None);
        return found.OrderByDescending(variant => variant.Confidence).First();
    }

    private static EcuInfoViewModel Create(Harness h, (VehicleDataService Service, VehicleDataLoadStatus Status) data)
        => new(h.Diagnostics, h.Session, data.Service, data.Status);

    [Fact]
    public async Task ChoosingAReference_RefreshesTheDefinitionsByItself_WithoutAnyButton()
    {
        var h = new Harness();
        var data = Definitions();
        var vm = Create(h, data);
        Assert.Equal(DefinitionState.NotLookedUp, vm.DefinitionLookup);

        h.Session.SetReferenceVehicle(await VariantAsync(data.Service, "TestMake", "Alpha", 2019, "T15"));
        await vm.PendingRefresh;

        Assert.Equal(DefinitionState.Matched, vm.DefinitionLookup);
        Assert.Equal("DefState_MatchedManual", vm.DefinitionStatusKey);
        Assert.Contains("Alpha", vm.VariantText);
        Assert.Contains(vm.EcuDefinitions, row => row.DisplayName == "Alpha engine ECU");
        Assert.Null(h.Session.Vehicle); // the car's own identity is never filled from the choice
    }

    [Fact]
    public async Task ChangingTheReference_ReplacesTheDefinitionsOfTheOldOne()
    {
        var h = new Harness();
        var data = Definitions();
        var vm = Create(h, data);
        h.Session.SetReferenceVehicle(await VariantAsync(data.Service, "TestMake", "Alpha", 2019, "T15"));
        await vm.PendingRefresh;
        Assert.Contains(vm.EcuDefinitions, row => row.DisplayName == "Alpha engine ECU");

        h.Session.SetReferenceVehicle(await VariantAsync(data.Service, "TestMake", "Beta", 2019, "B20"));
        await vm.PendingRefresh;

        Assert.Equal(DefinitionState.Matched, vm.DefinitionLookup);
        Assert.Contains("Beta", vm.VariantText);
        Assert.Contains(vm.EcuDefinitions, row => row.DisplayName == "Beta body ECU");
        Assert.DoesNotContain(vm.EcuDefinitions, row => row.DisplayName == "Alpha engine ECU");
    }

    [Fact]
    public async Task TwoChangesInARow_EndWithTheLastChoice()
    {
        var h = new Harness();
        var data = Definitions();
        var vm = Create(h, data);
        var alpha = await VariantAsync(data.Service, "TestMake", "Alpha", 2019, "T15");
        var beta = await VariantAsync(data.Service, "TestMake", "Beta", 2019, "B20");

        h.Session.SetReferenceVehicle(alpha);
        h.Session.SetReferenceVehicle(beta);
        await vm.PendingRefresh;

        Assert.Contains("Beta", vm.VariantText);
        Assert.DoesNotContain(vm.EcuDefinitions, row => row.DisplayName == "Alpha engine ECU");
    }

    [Fact]
    public async Task RemovingTheReference_WithNoCarIdentity_SaysThereIsNoVehicle_AndShowsNothing()
    {
        var h = new Harness();
        var data = Definitions();
        var vm = Create(h, data);
        h.Session.SetReferenceVehicle(await VariantAsync(data.Service, "TestMake", "Alpha", 2019, "T15"));
        await vm.PendingRefresh;

        h.Session.SetReferenceVehicle(null);
        await vm.PendingRefresh;

        Assert.Equal(DefinitionState.NoVehicle, vm.DefinitionLookup);
        Assert.Equal("DefState_NoVehicle", vm.DefinitionStatusKey);
        Assert.Empty(vm.EcuDefinitions);
        Assert.Null(vm.VariantText);
    }

    [Fact]
    public async Task RemovingTheReference_FallsBackToTheConnectedCarsOwnIdentity()
    {
        var h = new Harness();
        h.Session.SetVehicle(AlphaCar);
        var data = Definitions();
        var vm = Create(h, data);
        h.Session.SetReferenceVehicle(await VariantAsync(data.Service, "TestMake", "Beta", 2019, "B20"));
        await vm.PendingRefresh;
        Assert.Equal("DefState_MatchedManual", vm.DefinitionStatusKey);
        Assert.Contains("Beta", vm.VariantText);

        h.Session.SetReferenceVehicle(null);
        await vm.PendingRefresh;

        Assert.Equal("DefState_Matched", vm.DefinitionStatusKey);
        Assert.Contains("Alpha", vm.VariantText);
        Assert.Contains(vm.EcuDefinitions, row => row.DisplayName == "Alpha engine ECU");
    }

    [Fact]
    public async Task TheReference_SurvivesAChangeOfTheConnectedCar_ButNotTheEndOfTheSession()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var data = Definitions();
        var vm = Create(h, data);
        h.Session.SetReferenceVehicle(await VariantAsync(data.Service, "TestMake", "Beta", 2019, "B20"));
        await vm.PendingRefresh;

        h.Session.SetVehicle(AlphaCar);
        await vm.PendingRefresh;
        Assert.Equal("DefState_MatchedManual", vm.DefinitionStatusKey);

        h.Session.Clear();
        await vm.PendingRefresh;

        // The choice made for that car is gone with the session, and nothing of it is left on screen.
        Assert.Null(h.Session.ReferenceVehicle);
        Assert.NotEqual(DefinitionState.Matched, vm.DefinitionLookup);
        Assert.Empty(vm.EcuDefinitions);
        Assert.Null(vm.VariantText);
    }

    [Fact]
    public async Task TheReference_NeverChangesWhatTheEcuReported()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var data = Definitions();
        var vm = Create(h, data);
        await vm.ReadCommand.ExecuteAsync();
        var before = vm.Rows.Select(row => (row.Field, row.Status, row.ValueText, row.Identifier)).ToList();
        var vehicleBefore = h.Session.Vehicle;
        Assert.NotEmpty(before);

        h.Session.SetReferenceVehicle(await VariantAsync(data.Service, "TestMake", "Alpha", 2019, "T15"));
        await vm.PendingRefresh;

        Assert.Equal(before, vm.Rows.Select(row => (row.Field, row.Status, row.ValueText, row.Identifier)).ToList());
        Assert.Equal(vehicleBefore, h.Session.Vehicle);
        Assert.NotEmpty(vm.EcuDefinitions);
    }

    [Fact]
    public async Task WhenTheScanArrivesLater_TheChosenReferenceIsShownAgainWithTheNameHints()
    {
        var h = new Harness();
        var data = Definitions();
        var vm = Create(h, data);
        h.Session.SetReferenceVehicle(await VariantAsync(data.Service, "TestMake", "Alpha", 2019, "T15"));
        await vm.PendingRefresh;

        h.Session.SetScan(new[]
        {
            new EcuScanResult("scan-a", "Alpha engine ECU", EcuScanStatus.Responded, Array.Empty<DtcRecord>(), null),
        });
        await vm.PendingRefresh;

        Assert.Equal("DefState_MatchedManual", vm.DefinitionStatusKey);
        Assert.Equal("DefMatchYes", vm.EcuDefinitions.Single(row => row.DisplayName == "Alpha engine ECU").NameMatchKey);
    }

    [Fact]
    public async Task WhenTheSessionEnds_TheScreenSaysItIsNotConnected_InsteadOfShowingStaleRows()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = Create(h, Definitions());
        await vm.ReadCommand.ExecuteAsync();
        Assert.NotEmpty(vm.Rows);

        h.Session.Clear();

        Assert.Empty(vm.Rows);
        Assert.Equal("EcuInfoNoSession", vm.StatusKey);
    }

    [Fact]
    public async Task AnEcuThatWasNotReadYet_SaysSo()
    {
        var h = new Harness();
        var vm = Create(h, Definitions());

        await h.ConnectAndScanAsync();

        Assert.NotNull(vm.SelectedEcu);
        Assert.Empty(vm.Rows);
        Assert.Equal("EcuInfoNotRead", vm.StatusKey);
    }
}
