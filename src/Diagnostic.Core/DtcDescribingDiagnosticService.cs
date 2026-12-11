using Contracts;

namespace Diagnostic.Core;

/// <summary>
/// Adds descriptions to the trouble codes returned by another <see cref="IDiagnosticService"/>. An unknown
/// code keeps a null description. A failing source never changes the diagnostic status or the codes.
/// The caller keeps ownership of the inner service.
/// </summary>
public sealed class DtcDescribingDiagnosticService : IDiagnosticService
{
    private readonly IDiagnosticService _inner;
    private readonly IDtcDefinitionSource _definitions;

    public DtcDescribingDiagnosticService(IDiagnosticService inner, IDtcDefinitionSource definitions)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(definitions);
        _inner = inner;
        _definitions = definitions;
    }

    public Task<OperationResult<DiagnosticSessionInfo>> StartSessionAsync(
        string adapterId, VehicleIdentity? manualVehicle, CancellationToken ct) =>
        _inner.StartSessionAsync(adapterId, manualVehicle, ct);

    public Task<OperationResult<VehicleIdentity>> ReadVehicleIdentityAsync(Guid sessionId, CancellationToken ct) =>
        _inner.ReadVehicleIdentityAsync(sessionId, ct);

    public async Task<OperationResult<IReadOnlyList<EcuScanResult>>> FullScanAsync(
        Guid sessionId, CancellationToken ct)
    {
        var result = await _inner.FullScanAsync(sessionId, ct).ConfigureAwait(false);
        if (result.Data is null)
        {
            return result;
        }

        var ecus = new List<EcuScanResult>(result.Data.Count);
        string? problem = null;
        try
        {
            foreach (var ecu in result.Data)
            {
                var described = await DescribeAsync(ecu.Dtcs, ct).ConfigureAwait(false);
                problem ??= described.Problem;
                ecus.Add(ecu with { Dtcs = described.Records });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Cancelled(result);
        }

        return result with { Data = ecus, Message = Join(result.Message, problem) };
    }

    public async Task<OperationResult<IReadOnlyList<DtcRecord>>> ReadDtcsAsync(
        Guid sessionId, string ecuId, CancellationToken ct)
    {
        var result = await _inner.ReadDtcsAsync(sessionId, ecuId, ct).ConfigureAwait(false);
        if (result.Data is null)
        {
            return result;
        }

        try
        {
            var described = await DescribeAsync(result.Data, ct).ConfigureAwait(false);
            return result with { Data = described.Records, Message = Join(result.Message, described.Problem) };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Cancelled(result);
        }
    }

    public Task<OperationResult<IReadOnlyList<LiveDataPoint>>> ReadLiveDataAsync(
        Guid sessionId, string ecuId, IReadOnlyList<string> parameterIds, CancellationToken ct) =>
        _inner.ReadLiveDataAsync(sessionId, ecuId, parameterIds, ct);

    public Task<OperationResult<IReadOnlyList<DiscoveredEcu>>> DiscoverEcusAsync(
        Guid sessionId, CancellationToken ct) =>
        _inner.DiscoverEcusAsync(sessionId, ct);

    public Task<OperationResult<FreezeFrameRecord?>> ReadFreezeFrameAsync(
        Guid sessionId, string ecuId, string? dtcCode, CancellationToken ct) =>
        _inner.ReadFreezeFrameAsync(sessionId, ecuId, dtcCode, ct);

    public Task<OperationResult<EcuInfo>> ReadEcuInfoAsync(Guid sessionId, string ecuId, CancellationToken ct) =>
        _inner.ReadEcuInfoAsync(sessionId, ecuId, ct);

    private static OperationResult<T> Cancelled<T>(OperationResult<T> result) =>
        result with
        {
            Status = OperationStatus.Cancelled,
            Data = default,
            Message = "The operation was cancelled.",
            ErrorCode = "Cancelled",
        };

    private static string? Join(string? message, string? addition) =>
        addition is null ? message : message is null ? addition : $"{message} {addition}";

    private async Task<(IReadOnlyList<DtcRecord> Records, string? Problem)> DescribeAsync(
        IReadOnlyList<DtcRecord> records, CancellationToken ct)
    {
        var described = new List<DtcRecord>(records.Count);
        try
        {
            foreach (var record in records)
            {
                var definition = record.Description is null
                    ? await _definitions.FindGenericAsync(record.Code, ct).ConfigureAwait(false)
                    : null;
                described.Add(definition is null
                    ? record
                    : record with { Description = definition.Description, SourceId = definition.SourceId });
            }

            return (described, null);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            return (records, $"Trouble code descriptions are unavailable: {ex.Message}");
        }
    }
}
