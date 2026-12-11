namespace Contracts;

public interface IDiagnosticService
{
    Task<OperationResult<DiagnosticSessionInfo>> StartSessionAsync(
        string adapterId, VehicleIdentity? manualVehicle, CancellationToken ct);

    Task<OperationResult<VehicleIdentity>> ReadVehicleIdentityAsync(
        Guid sessionId, CancellationToken ct);

    Task<OperationResult<IReadOnlyList<EcuScanResult>>> FullScanAsync(
        Guid sessionId, CancellationToken ct);

    Task<OperationResult<IReadOnlyList<DtcRecord>>> ReadDtcsAsync(
        Guid sessionId, string ecuId, CancellationToken ct);

    Task<OperationResult<IReadOnlyList<LiveDataPoint>>> ReadLiveDataAsync(
        Guid sessionId, string ecuId, IReadOnlyList<string> parameterIds,
        CancellationToken ct);

    /// <summary>
    /// Lists the ECUs that answer one read-only functional request on the connected adapter. An
    /// implementation that does not provide this method returns Unsupported. The ids it returns are not
    /// yet accepted by the other methods, which accept only the generic ECU id obd2.
    /// </summary>
    Task<OperationResult<IReadOnlyList<DiscoveredEcu>>> DiscoverEcusAsync(
        Guid sessionId, CancellationToken ct) =>
        Task.FromResult(new OperationResult<IReadOnlyList<DiscoveredEcu>>(
            OperationStatus.Unsupported,
            null,
            "This diagnostic service does not discover ECUs.",
            "NotImplemented",
            DateTimeOffset.UtcNow,
            false));

    Task<OperationResult<FreezeFrameRecord?>> ReadFreezeFrameAsync(
        Guid sessionId, string ecuId, string? dtcCode, CancellationToken ct);

    /// <summary>
    /// Reads identification fields of one ECU. Each field has its own status in <see cref="EcuInfo.Entries"/>.
    /// An implementation that does not provide this method returns Unsupported.
    /// </summary>
    Task<OperationResult<EcuInfo>> ReadEcuInfoAsync(
        Guid sessionId, string ecuId, CancellationToken ct) =>
        Task.FromResult(new OperationResult<EcuInfo>(
            OperationStatus.Unsupported,
            null,
            "This diagnostic service does not read ECU information.",
            "NotImplemented",
            DateTimeOffset.UtcNow,
            false));
}
