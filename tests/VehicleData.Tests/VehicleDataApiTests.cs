using Contracts;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>The API that screens call (VehicleSelectionService), on the real seed data and on missing or broken data.</summary>
public sealed class VehicleDataApiTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vdapi-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private string DefinitionPath()
    {
        Directory.CreateDirectory(_dir);
        return Path.Combine(_dir, "defs.json");
    }

    private VehicleSelectionService NotLoaded() => new(new VehicleDataService(DefinitionPath()));

    private VehicleSelectionService Loaded()
    {
        var data = new VehicleDataService(DefinitionPath());
        var result = data.LoadOrSeed(RepoFiles.Find("data", "vehicle-definitions", "sources", "seed_data.json"));
        Assert.Equal(OperationStatus.Success, result.Status);
        return new VehicleSelectionService(data);
    }

    // ---- no data ----

    [Fact]
    public async Task Without_data_every_data_query_reports_DATA_NOT_LOADED_and_nothing_throws()
    {
        var service = NotLoaded();

        Assert.Equal("DATA_NOT_LOADED", service.SearchEcus("engine").ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", service.ListPids().ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", service.FindPid(1, 5).ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", service.DecodePid(1, 5, new byte[] { 1 }).ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", service.SearchDtcs("P0").ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", service.GetDataInfo().ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", (await service.GetSourceAsync("x", Ct)).ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", (await service.GetEcusForVehicleAsync("v:1", Ct)).ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", (await service.GetParametersAsync("e:1", Ct)).ErrorCode);
    }

    [Fact]
    public void Without_data_a_trouble_code_is_still_explained_by_its_structure_and_says_no_data_was_used()
    {
        var result = NotLoaded().ExplainDtc("P0300");

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(DtcSystem.Powertrain, result.Data!.System);
        Assert.Null(result.Data.Definition);
        Assert.False(result.Data.DefinitionDataLoaded);
    }

    [Fact]
    public void A_corrupt_definition_file_leaves_no_half_loaded_data()
    {
        var path = DefinitionPath();
        File.WriteAllText(path, "{ this is not json");
        var data = new VehicleDataService(path);

        var result = data.Load();

        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Null(data.Reader);
        Assert.Null(data.Definitions);
        Assert.Equal("DATA_NOT_LOADED", new VehicleSelectionService(data).SearchEcus(null).ErrorCode);
    }

    // ---- ECU ----

    [Fact]
    public async Task The_ecus_of_a_found_vehicle_and_their_parameters_can_be_listed()
    {
        var service = Loaded();
        var vehicle = (await service.SearchVehiclesAsync("Toyota", "Corolla", 2021, null, Ct)).Data!.First();

        var ecus = await service.GetEcusForVehicleAsync(vehicle.DefinitionId, Ct);
        Assert.Equal(OperationStatus.Success, ecus.Status);
        Assert.NotEmpty(ecus.Data!);

        var parameters = await service.GetParametersAsync(ecus.Data![0].EcuDefinitionId, Ct);
        Assert.Equal(OperationStatus.Success, parameters.Status);
        var coolant = Assert.Single(parameters.Data!, p => p.ParameterId == "PID:0x05");
        Assert.Equal("Engine coolant temperature", coolant.Name);
        Assert.Equal(-40, coolant.MinValue);
        Assert.Equal(215, coolant.MaxValue);
        Assert.Equal(1, coolant.ByteLength);
    }

    [Fact]
    public void Ecu_search_finds_definitions_by_text()
    {
        var result = Loaded().SearchEcus("transmission");

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("Transmission ECU (OBD-II)", Assert.Single(result.Data!).Name);
        Assert.Equal("INVALID_ARGUMENT", Loaded().SearchEcus("x", limit: 0).ErrorCode);
    }

    [Fact]
    public async Task Blank_ids_are_invalid_arguments_and_unknown_ids_give_empty_lists()
    {
        var service = Loaded();

        Assert.Equal("INVALID_ARGUMENT", (await service.GetEcusForVehicleAsync(" ", Ct)).ErrorCode);
        Assert.Equal("INVALID_ARGUMENT", (await service.GetParametersAsync(null, Ct)).ErrorCode);
        Assert.Empty((await service.GetEcusForVehicleAsync("v:99999", Ct)).Data!);
        Assert.Empty((await service.GetParametersAsync("e:99999", Ct)).Data!);
    }

    // ---- PID ----

    [Fact]
    public void A_pid_is_found_listed_and_decoded()
    {
        var service = Loaded();

        Assert.NotEmpty(service.ListPids().Data!);
        Assert.Equal("Engine speed", service.FindPid(1, 12).Data!.Name);

        var decoded = service.DecodePid(1, 12, new byte[] { 0x1A, 0xF8 });
        Assert.Equal(OperationStatus.Success, decoded.Status);
        Assert.Equal(1726, decoded.Data!.Value);
        Assert.Equal("rpm", decoded.Data.Definition!.Unit);
    }

    [Fact]
    public void Pid_problems_have_their_own_codes()
    {
        var service = Loaded();

        Assert.Equal("PID_UNKNOWN", service.FindPid(1, 250).ErrorCode);
        Assert.Equal("PID_UNKNOWN", service.DecodePid(1, 250, new byte[] { 1 }).ErrorCode);
        Assert.Equal("PID_WRONG_LENGTH", service.DecodePid(1, 12, new byte[] { 1 }).ErrorCode);
        Assert.Equal("INVALID_ARGUMENT", service.DecodePid(1, 12, Array.Empty<byte>()).ErrorCode);
        Assert.Equal("INVALID_ARGUMENT", service.DecodePid(1, 12, null).ErrorCode);
    }

    // ---- DTC ----

    [Fact]
    public void A_trouble_code_is_explained_with_its_recorded_definition()
    {
        var result = Loaded().ExplainDtc("p0301");

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(DtcSubsystem.IgnitionOrMisfire, result.Data!.Subsystem);
        Assert.Equal("Cylinder 1 misfire detected", result.Data.Definition);
        Assert.True(result.Data.DefinitionDataLoaded);
    }

    [Fact]
    public void A_malformed_trouble_code_returns_INVALID_DTC()
    {
        var result = Loaded().ExplainDtc("hello");

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal("INVALID_DTC", result.ErrorCode);
    }

    // ---- data and sources ----

    [Fact]
    public async Task The_data_info_and_every_source_are_documented_with_a_licence()
    {
        var service = Loaded();

        var info = service.GetDataInfo().Data!;
        Assert.False(info.ContainsSampleData, "the shipped seed must not contain sample data");
        Assert.Equal(64, info.ContentSha256.Length);
        Assert.True(info.RowCounts["pid_definitions"] > 0);
        Assert.True(info.RowCounts["dtc_definitions"] > 0);
        Assert.NotEmpty(info.Sources);
        Assert.All(info.Sources, source =>
        {
            Assert.False(string.IsNullOrWhiteSpace(source.License), source.SourceId + " has no licence");
            Assert.NotEqual(VerificationLevel.SampleUnverified, source.Verification);
        });

        var one = await service.GetSourceAsync(info.Sources[0].SourceId, Ct);
        Assert.Equal(OperationStatus.Success, one.Status);
        Assert.Equal(info.Sources[0].SourceId, one.Data!.SourceId);
    }

    [Fact]
    public async Task An_unknown_or_blank_source_is_reported()
    {
        var service = Loaded();

        Assert.Equal("SOURCE_UNKNOWN", (await service.GetSourceAsync("no-such-source", Ct)).ErrorCode);
        Assert.Equal("INVALID_ARGUMENT", (await service.GetSourceAsync("  ", Ct)).ErrorCode);
    }
}
