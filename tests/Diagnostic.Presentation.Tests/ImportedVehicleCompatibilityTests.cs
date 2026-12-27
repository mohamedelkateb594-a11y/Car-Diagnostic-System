using System.Text;
using Contracts;
using Diagnostic.Core;
using Diagnostic.Presentation.Services;
using VehicleData;
using VehicleData.Import;

namespace Diagnostic.Presentation.Tests;

/// <summary>
/// Import, vehicle data, session and engine together: an imported vehicle names a car and enables nothing.
/// All vehicles are invented TEST DATA; the engine runs over the simulated adapter.
/// </summary>
public sealed class ImportedVehicleCompatibilityTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private const string Seed = """
        {"meta":{"format_version":1,"data_version":1},
         "sources":[{"key":"s","name":"test","license":"test-only","verification":"standard"}],
         "generic_ecus":[{"name":"Generic","protocol":"OBD-II","source":"s"}],
         "pids":[{"service":1,"pid":12,"num_bytes":1,"name":"Engine speed","formula":"A","source":"s"}],
         "manufacturers":[{"name":"SeedMake","source":"s","models":[{"name":"One","source":"s",
           "variants":[{"year_from":2010,"year_to":2012,"engine_code":"A1","source":"s"}]}]}]}
        """;

    // The file claims an official source, its own ECU, a generic ECU, a PID and a trouble code.
    private const string Imported = """
        {"sources":[{"key":"u","name":"mine","license":"own","verification":"official",
           "url":"https://example.invalid","retrieved_at":"2026-12-01","notes":"claimed"}],
         "generic_ecus":[{"name":"Claimed generic","protocol":"UDS","source":"u"}],
         "pids":[{"service":1,"pid":13,"num_bytes":1,"name":"Claimed PID","formula":"A","source":"u"}],
         "manufacturers":[{"name":"NewMake","source":"u","models":[{"name":"Car","source":"u",
           "variants":[{"year_from":2015,"year_to":2016,"engine_code":"Z9","source":"u",
             "ecus":[{"name":"Claimed engine ECU","protocol":"UDS","source":"u"}]}]}]}],
         "dtcs":[{"code":"P0001","description":"Claimed meaning","source":"u"}]}
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "compat-" + Guid.NewGuid().ToString("N"));
    private readonly VehicleDataService _data;

    public ImportedVehicleCompatibilityTests()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "vehicle-definitions.json");
        File.WriteAllText(path, Seed);
        _data = new VehicleDataService(path);
        _data.Load();

        var file = Path.Combine(_dir, "import.json");
        File.WriteAllBytes(file, Encoding.UTF8.GetBytes(Imported));
        var import = new VehicleImportService(_data, () => null);
        var result = import.Apply(import.Plan(UserFileReader.Read(file), ImportPolicy.AbortOnConflict));
        Assert.True(result.Success, result.Message);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private async Task<VehicleVariantInfo> VehicleAsync(string make) =>
        Assert.Single(await _data.Reader!.SearchAsync(make, null, null, null, Ct));

    [Fact]
    public async Task ImportedVehicle_IsFound_ButHasNoEcuProtocolOrParameter()
    {
        var reader = _data.Reader!;
        var imported = await VehicleAsync("NewMake");

        Assert.True(DiagnosticCompatibility.IsIdentityOnly(imported.SourceId));
        Assert.Equal(VerificationLevel.SampleUnverified, imported.Verification);
        Assert.Empty(await reader.GetEcusAsync(imported.DefinitionId, Ct));

        // The reviewed vehicle keeps only the reviewed ECU and PID: nothing from the file reached them.
        var seeded = await VehicleAsync("SeedMake");
        Assert.False(DiagnosticCompatibility.IsIdentityOnly(seeded.SourceId));
        var ecu = Assert.Single(await reader.GetEcusAsync(seeded.DefinitionId, Ct));
        Assert.Equal("Generic", ecu.DisplayName);
        Assert.Equal("PID:0x0C", Assert.Single(await reader.GetParametersAsync(ecu.EcuDefinitionId, Ct)).ParameterId);
    }

    [Fact]
    public async Task ImportedTroubleCodeText_IsNeverAttachedToAReadCode()
    {
        var record = await _data.Reader!.FindDtcAsync("P0001", null, Ct);
        var source = await _data.Reader!.GetSourceAsync(record!.SourceId!, Ct);

        // The engine's description source accepts only cross-checked or better.
        Assert.Equal(VerificationLevel.SampleUnverified, source!.Verification);
    }

    [Fact]
    public async Task SelectingAnImportedVehicle_RefusesEveryDiagnosticFunction_UntilItIsDeselected()
    {
        var harness = new Harness();
        await harness.ConnectAndScanAsync();
        var sessionId = harness.Session.Info!.SessionId;
        var ecu = harness.Session.SelectedEcuId!;
        var compatibility = new ReferenceVehicleCompatibility(harness.Session);
        var gated = new CompatibilityGatedDiagnosticService(harness.Diagnostics, compatibility);

        harness.Session.SetReferenceVehicle(await VehicleAsync("NewMake"));

        AssertRefused(await gated.FullScanAsync(sessionId, Ct));
        AssertRefused(await gated.DiscoverEcusAsync(sessionId, Ct));
        AssertRefused(await gated.ReadDtcsAsync(sessionId, ecu, Ct));
        AssertRefused(await gated.ReadLiveDataAsync(sessionId, ecu, new[] { "PID:0x0C" }, Ct));
        AssertRefused(await gated.ReadFreezeFrameAsync(sessionId, ecu, null, Ct));
        AssertRefused(await gated.ReadEcuInfoAsync(sessionId, ecu, Ct));

        // Reading who the connected car says it is makes no support claim.
        var identity = await gated.ReadVehicleIdentityAsync(sessionId, Ct);
        Assert.NotEqual(CompatibilityGatedDiagnosticService.ErrorCode, identity.ErrorCode);

        harness.Session.SetReferenceVehicle(await VehicleAsync("SeedMake"));
        var read = await gated.ReadDtcsAsync(sessionId, ecu, Ct);
        Assert.NotEqual(CompatibilityGatedDiagnosticService.ErrorCode, read.ErrorCode);
        Assert.NotNull(read.Data);
    }

    [Fact]
    public async Task ImportedVehicle_ClearAndParameterList_NeverReachTheInnerService()
    {
        var session = new AppSession();
        var compatibility = new ReferenceVehicleCompatibility(session);
        var inner = new Recording();
        var clear = new CompatibilityGatedDtcClearService(inner, compatibility);
        var parameters = new CompatibilityGatedLiveParameterSource(inner, compatibility);
        session.SetReferenceVehicle(await VehicleAsync("NewMake"));

        AssertRefused(await clear.ClearAsync(true, Ct));
        AssertRefused(await parameters.GetSupportedAsync(Guid.NewGuid(), "obd2", Ct));
        Assert.Equal(0, inner.Calls);

        session.SetReferenceVehicle(null);
        await clear.ClearAsync(true, Ct);
        await parameters.GetSupportedAsync(Guid.NewGuid(), "obd2", Ct);
        Assert.Equal(2, inner.Calls);
    }

    private static void AssertRefused<T>(OperationResult<T> result)
    {
        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal(CompatibilityGatedDiagnosticService.ErrorCode, result.ErrorCode);
    }

    private sealed class Recording : IDtcClearService, ILiveParameterSource
    {
        public int Calls { get; private set; }

        public Task<OperationResult<bool>> ClearAsync(bool confirmed, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new OperationResult<bool>(
                OperationStatus.Success, true, null, null, DateTimeOffset.UtcNow, true));
        }

        public Task<OperationResult<IReadOnlyList<LiveParameterInfo>>> GetSupportedAsync(
            Guid sessionId, string ecuId, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new OperationResult<IReadOnlyList<LiveParameterInfo>>(
                OperationStatus.Success, Array.Empty<LiveParameterInfo>(), null, null, DateTimeOffset.UtcNow, true));
        }
    }
}
