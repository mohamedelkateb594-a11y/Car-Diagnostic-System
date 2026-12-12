using Contracts;
using Diagnostic.Presentation.ViewModels;
using VehicleData;

namespace Diagnostic.Presentation.Tests;

public sealed class EcuInfoViewModelTests : IDisposable
{
    // Invented rows only (source verification sample_unverified / standard). Not real vehicle data.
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
                  "ecus": [ { "name": "Test engine ECU", "protocol": "UDS CAN", "tx_id": "7E0", "rx_id": "7E8", "source": "test-sample",
                    "dids": [ { "did": 61840, "name": "VIN", "data_type": "ascii", "length": 17, "source": "test-sample" } ],
                    "supported_services": [ { "protocol_family": "UDS", "service_id": 34, "name": "ReadDataByIdentifier", "risk_level": "read", "source": "test-std" } ] } ] },
                { "year_from": 2018, "year_to": null, "engine_code": null, "source": "test-sample" }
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

    private static readonly VehicleIdentity TestVehicle = new(null, "TestMake", "Alpha", 2019, "T15", null);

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
        var dir = Path.Combine(Path.GetTempPath(), "ecuinfo-" + Guid.NewGuid().ToString("N"));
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

    // ---- the live read through the engine ----

    [Fact]
    public async Task Read_ShowsOneRowPerEntry_EachWithItsOwnEngineStatus()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = Create(h, Definitions(null));

        await vm.ReadCommand.ExecuteAsync();

        Assert.NotEmpty(vm.Rows);
        Assert.All(vm.Rows, row =>
        {
            Assert.StartsWith("OpStatus_", row.StatusKey);
            Assert.StartsWith("EcuField_", row.FieldKey);
        });
        Assert.StartsWith("OpStatus_", vm.StatusKey);
    }

    [Fact]
    public async Task AnEntryWithoutAValue_ShowsADash_NeverADefault()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = Create(h, Definitions(null));

        await vm.ReadCommand.ExecuteAsync();

        var withoutValue = vm.Rows.Where(row =>
            row.Status is not (OperationStatus.Success or OperationStatus.PartialSuccess)).ToList();
        Assert.All(withoutValue, row => Assert.Equal(EcuInfoViewModel.NoValue, row.ValueText));
    }

    [Fact]
    public async Task TheSimulatedSedan_ReportsAtLeastOneValue()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = Create(h, Definitions(null));

        await vm.ReadCommand.ExecuteAsync();

        Assert.Contains(vm.Rows, row => row.ValueText != EcuInfoViewModel.NoValue);
    }

    [Fact]
    public void Read_IsDisabled_WithoutASession()
    {
        var h = new Harness();
        var vm = Create(h, Definitions(null));

        Assert.False(vm.ReadCommand.CanExecute(null));
    }

    [Fact]
    public async Task TheLiveSource_IsLabelledSimulated_ForTheSimulatedEngine()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = Create(h, Definitions(null));

        Assert.Equal(h.Session.IsSimulated ? "EcuSrcLiveSimulated" : "EcuSrcLive", vm.LiveSourceKey);
    }

    // ---- reference definitions from VehicleDataService ----

    [Fact]
    public async Task WithoutADefinitionDatabase_TheLiveReadStillWorks_AndNothingIsInventedInItsPlace()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        h.Session.SetVehicle(TestVehicle);
        var vm = Create(h, Definitions(null));

        await vm.ReadCommand.ExecuteAsync();

        Assert.NotEmpty(vm.Rows);
        Assert.Equal(DefinitionState.Unavailable, vm.DefinitionLookup);
        Assert.Equal("DefState_Unavailable", vm.DefinitionStatusKey);
        Assert.Empty(vm.EcuDefinitions);
        Assert.Null(vm.VariantText);
        Assert.Contains("DB_NOT_FOUND", vm.DefinitionDetail);
    }

    [Fact]
    public async Task TheVehicleFromTheSession_IsMatchedToAVariant_AndItsEcuDefinitionsAreListed()
    {
        var h = new Harness();
        h.Session.SetVehicle(TestVehicle);
        var vm = Create(h, Definitions(Fixture));

        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(DefinitionState.Matched, vm.DefinitionLookup);
        Assert.True(vm.HasMatchedVariant);
        Assert.Contains("TestMake", vm.VariantText);
        Assert.Contains("Alpha", vm.VariantText);
        Assert.Equal("Invented test data", vm.VariantSourceName);
        Assert.Equal("DefVerification_SampleUnverified", vm.VariantVerificationKey);
        Assert.True(vm.ContainsSampleData);
        Assert.Equal(7, vm.DefinitionDataVersion);
        Assert.Equal(
            new[] { "Generic OBD-II", "Test engine ECU" },
            vm.EcuDefinitions.Select(row => row.DisplayName).OrderBy(name => name, StringComparer.Ordinal).ToArray());

        var specific = vm.EcuDefinitions.Single(row => row.DisplayName == "Test engine ECU");
        Assert.Equal("7E0 / 7E8", specific.CanIds);
        Assert.Equal("DefSupport_Supported", specific.ApplicabilityKey);
        var generic = vm.EcuDefinitions.Single(row => row.DisplayName == "Generic OBD-II");
        Assert.Equal("DefSupport_Unknown", generic.ApplicabilityKey);
    }

    [Fact]
    public async Task DefinitionsAndTheLiveRead_AreSeparateLists_AndTheDefinitionsDoNotChangeTheLiveRows()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        h.Session.SetVehicle(TestVehicle);
        var withDefinitions = Create(h, Definitions(Fixture));
        var withoutDefinitions = Create(h, Definitions(null));

        await withDefinitions.ReadCommand.ExecuteAsync();
        await withoutDefinitions.ReadCommand.ExecuteAsync();

        Assert.NotEmpty(withDefinitions.EcuDefinitions);
        Assert.Equal(
            withoutDefinitions.Rows.Select(row => (row.Field, row.Status, row.ValueText, row.Identifier)).ToList(),
            withDefinitions.Rows.Select(row => (row.Field, row.Status, row.ValueText, row.Identifier)).ToList());
        Assert.DoesNotContain(withDefinitions.Rows, row => row.ValueText is "7E0" or "7E8" or "Test engine ECU");
    }

    [Fact]
    public async Task ANameMatch_FollowsTheEcuSelectedFromTheLastScan_AndIsOnlyAHint()
    {
        var h = new Harness();
        h.Session.SetVehicle(TestVehicle);
        h.Session.SetScan(new[] { Responded("scan-a", "Generic OBD-II"), Responded("scan-b", "Test engine ECU") });
        var vm = Create(h, Definitions(Fixture));
        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal("scan-a", vm.SelectedEcu?.EcuId);
        Assert.Equal("DefMatchYes", vm.EcuDefinitions.Single(row => row.DisplayName == "Generic OBD-II").NameMatchKey);
        Assert.Equal("DefMatchNo", vm.EcuDefinitions.Single(row => row.DisplayName == "Test engine ECU").NameMatchKey);

        vm.SelectedEcu = vm.AvailableEcus.Single(ecu => ecu.EcuId == "scan-b");

        Assert.Equal("DefMatchNo", vm.EcuDefinitions.Single(row => row.DisplayName == "Generic OBD-II").NameMatchKey);
        Assert.Equal("DefMatchYes", vm.EcuDefinitions.Single(row => row.DisplayName == "Test engine ECU").NameMatchKey);
    }

    [Fact]
    public async Task AScannedEcuWhoseNameMatchesNoDefinition_IsNotPairedWithAnyOfThem()
    {
        var h = new Harness();
        h.Session.SetVehicle(TestVehicle);
        h.Session.SetScan(new[] { Responded("scan-x", "Body control module") });
        var vm = Create(h, Definitions(Fixture));

        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(DefinitionState.Matched, vm.DefinitionLookup);
        Assert.NotEmpty(vm.EcuDefinitions);
        Assert.All(vm.EcuDefinitions, row => Assert.Equal("DefMatchNo", row.NameMatchKey));
    }

    [Fact]
    public async Task WithoutAScan_NoDefinitionIsMarkedAsTheSelectedEcu()
    {
        var h = new Harness();
        h.Session.SetVehicle(TestVehicle);
        var vm = Create(h, Definitions(Fixture));

        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Null(vm.SelectedEcu);
        Assert.All(vm.EcuDefinitions, row => Assert.Equal("DefMatchNoEcu", row.NameMatchKey));
    }

    [Fact]
    public async Task AVehicleWithNoDefinition_ReportsNoMatch_AndShowsNothing()
    {
        var h = new Harness();
        h.Session.SetVehicle(new VehicleIdentity(null, "NoSuchMake", "NoSuchModel", 2019, null, null));
        var vm = Create(h, Definitions(Fixture));

        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(DefinitionState.NoMatch, vm.DefinitionLookup);
        Assert.Empty(vm.EcuDefinitions);
        Assert.Null(vm.VariantText);
    }

    [Fact]
    public async Task WithoutAVehicleIdentity_NoLookupIsMade()
    {
        var h = new Harness();
        var vm = Create(h, Definitions(Fixture));

        await vm.LookupDefinitionsCommand.ExecuteAsync();

        Assert.Equal(DefinitionState.NoVehicle, vm.DefinitionLookup);
        Assert.Empty(vm.EcuDefinitions);
    }

    [Fact]
    public async Task AChangedVehicle_DiscardsDefinitionsMatchedToThePreviousOne()
    {
        var h = new Harness();
        h.Session.SetVehicle(TestVehicle);
        var vm = Create(h, Definitions(Fixture));
        await vm.LookupDefinitionsCommand.ExecuteAsync();
        Assert.NotEmpty(vm.EcuDefinitions);

        h.Session.SetVehicle(new VehicleIdentity(null, "NoSuchMake", "NoSuchModel", 2019, null, null));

        Assert.Equal(DefinitionState.NotLookedUp, vm.DefinitionLookup);
        Assert.Empty(vm.EcuDefinitions);
    }
}
