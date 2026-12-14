using Contracts;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>An IDiagnosticService whose answers the test chooses. Not a vehicle and not the real engine.</summary>
internal sealed class FakeDiagnosticService : IDiagnosticService
{
    public Func<Task<OperationResult<IReadOnlyList<DiscoveredEcu>>>>? OnDiscover { get; set; }

    public Func<string, IReadOnlyList<string>, Task<OperationResult<IReadOnlyList<LiveDataPoint>>>>? OnLive { get; set; }

    public Func<Task<OperationResult<IReadOnlyList<DtcRecord>>>>? OnDtcs { get; set; }

    public Func<string?, Task<OperationResult<FreezeFrameRecord?>>>? OnFreeze { get; set; }

    public List<string[]> LiveRequests { get; } = new();

    public int FreezeRequests { get; private set; }

    public static OperationResult<T> Ok<T>(T data, bool simulated = false) =>
        new(OperationStatus.Success, data, null, null, DateTimeOffset.UtcNow, simulated);

    public static OperationResult<T> Err<T>(OperationStatus status, string code, string? message = null) =>
        new(status, default, message, code, DateTimeOffset.UtcNow, false);

    public Task<OperationResult<DiagnosticSessionInfo>> StartSessionAsync(
        string adapterId, VehicleIdentity? manualVehicle, CancellationToken ct) => throw new NotSupportedException();

    public Task<OperationResult<VehicleIdentity>> ReadVehicleIdentityAsync(Guid sessionId, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<OperationResult<IReadOnlyList<EcuScanResult>>> FullScanAsync(Guid sessionId, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<OperationResult<IReadOnlyList<DtcRecord>>> ReadDtcsAsync(Guid sessionId, string ecuId, CancellationToken ct) =>
        OnDtcs is null
            ? Task.FromResult(Err<IReadOnlyList<DtcRecord>>(OperationStatus.Unsupported, "NotImplemented"))
            : OnDtcs();

    public Task<OperationResult<IReadOnlyList<LiveDataPoint>>> ReadLiveDataAsync(
        Guid sessionId, string ecuId, IReadOnlyList<string> parameterIds, CancellationToken ct)
    {
        LiveRequests.Add(parameterIds.ToArray());
        return OnLive is null
            ? Task.FromResult(Err<IReadOnlyList<LiveDataPoint>>(OperationStatus.Unsupported, "NotImplemented"))
            : OnLive(ecuId, parameterIds);
    }

    public Task<OperationResult<IReadOnlyList<DiscoveredEcu>>> DiscoverEcusAsync(Guid sessionId, CancellationToken ct) =>
        OnDiscover is null
            ? Task.FromResult(Err<IReadOnlyList<DiscoveredEcu>>(OperationStatus.Unsupported, "NotImplemented"))
            : OnDiscover();

    public Task<OperationResult<FreezeFrameRecord?>> ReadFreezeFrameAsync(
        Guid sessionId, string ecuId, string? dtcCode, CancellationToken ct)
    {
        FreezeRequests++;
        return OnFreeze is null
            ? Task.FromResult(Err<FreezeFrameRecord?>(OperationStatus.Unsupported, "NotImplemented"))
            : OnFreeze(dtcCode);
    }
}
