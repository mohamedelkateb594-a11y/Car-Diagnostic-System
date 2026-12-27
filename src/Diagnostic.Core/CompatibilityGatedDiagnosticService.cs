using Contracts;

namespace Diagnostic.Core;

/// <summary>Says whether diagnostic and service functions may run for the vehicle currently chosen.</summary>
public interface IDiagnosticCompatibility
{
    /// <summary>Null when nothing forbids them; otherwise why there is no trusted compatibility profile.</summary>
    string? BlockReason { get; }
}

/// <summary>
/// Refuses diagnostic functions, before anything is sent to the vehicle, while <see cref="IDiagnosticCompatibility"/>
/// reports a reason. Starting a session and reading the vehicle's own identity stay available: they identify the car
/// and claim no support. The caller keeps ownership of the inner service.
/// </summary>
public sealed class CompatibilityGatedDiagnosticService : IDiagnosticService
{
    public const string ErrorCode = "NoCompatibilityProfile";

    private readonly IDiagnosticService _inner;
    private readonly IDiagnosticCompatibility _compatibility;

    public CompatibilityGatedDiagnosticService(IDiagnosticService inner, IDiagnosticCompatibility compatibility)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(compatibility);
        _inner = inner;
        _compatibility = compatibility;
    }

    /// <summary>The refusal every gated function returns. Nothing was sent, so it is not device data.</summary>
    public static OperationResult<T> Refused<T>(string reason) =>
        new(OperationStatus.Unsupported, default, reason, ErrorCode, DateTimeOffset.UtcNow, false);

    private Task<OperationResult<T>> Gate<T>(Func<Task<OperationResult<T>>> run) =>
        _compatibility.BlockReason is { } reason ? Task.FromResult(Refused<T>(reason)) : run();

    public Task<OperationResult<DiagnosticSessionInfo>> StartSessionAsync(
        string adapterId, VehicleIdentity? manualVehicle, CancellationToken ct) =>
        _inner.StartSessionAsync(adapterId, manualVehicle, ct);

    public Task<OperationResult<VehicleIdentity>> ReadVehicleIdentityAsync(Guid sessionId, CancellationToken ct) =>
        _inner.ReadVehicleIdentityAsync(sessionId, ct);

    public Task<OperationResult<IReadOnlyList<EcuScanResult>>> FullScanAsync(Guid sessionId, CancellationToken ct) =>
        Gate(() => _inner.FullScanAsync(sessionId, ct));

    public Task<OperationResult<IReadOnlyList<DtcRecord>>> ReadDtcsAsync(
        Guid sessionId, string ecuId, CancellationToken ct) =>
        Gate(() => _inner.ReadDtcsAsync(sessionId, ecuId, ct));

    public Task<OperationResult<IReadOnlyList<LiveDataPoint>>> ReadLiveDataAsync(
        Guid sessionId, string ecuId, IReadOnlyList<string> parameterIds, CancellationToken ct) =>
        Gate(() => _inner.ReadLiveDataAsync(sessionId, ecuId, parameterIds, ct));

    public Task<OperationResult<IReadOnlyList<DiscoveredEcu>>> DiscoverEcusAsync(
        Guid sessionId, CancellationToken ct) =>
        Gate(() => _inner.DiscoverEcusAsync(sessionId, ct));

    public Task<OperationResult<FreezeFrameRecord?>> ReadFreezeFrameAsync(
        Guid sessionId, string ecuId, string? dtcCode, CancellationToken ct) =>
        Gate(() => _inner.ReadFreezeFrameAsync(sessionId, ecuId, dtcCode, ct));

    public Task<OperationResult<EcuInfo>> ReadEcuInfoAsync(Guid sessionId, string ecuId, CancellationToken ct) =>
        Gate(() => _inner.ReadEcuInfoAsync(sessionId, ecuId, ct));
}
