using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core;

/// <summary>
/// Reads the check engine light state and the readiness monitors (OBD-II service 01 PID 01) over the
/// current connection. Not part of the shared contracts.
/// </summary>
public sealed class MonitorStatusReader
{
    private const byte FirstSupportPid = 0x00;

    private readonly VciConnectionManager _connection;

    public MonitorStatusReader(VciConnectionManager connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
    }

    /// <summary>
    /// Support is checked first, and unknown support is never treated as support. Both requests use the
    /// same connection.
    /// </summary>
    public Task<OperationResult<Obd2MonitorStatus>> ReadAsync(CancellationToken ct) =>
        ReadAsync(DiagnosticService.Obd2EcuId, ct);

    /// <summary>The same read for the generic ECU or for one readable discovered ECU.</summary>
    public async Task<OperationResult<Obd2MonitorStatus>> ReadAsync(string ecuId, CancellationToken ct)
    {
        if (!EcuExchange.IsReadable(_connection, ecuId))
        {
            return Results.Fail<Obd2MonitorStatus>(
                OperationStatus.Unsupported,
                EcuExchange.UnknownEcuCode,
                $"Use '{DiagnosticService.Obd2EcuId}' or the id of a readable discovered ECU.",
                _connection.Time,
                false);
        }

        var generation = _connection.Generation;
        var support = await ExchangeAsync(
            ecuId,
            generation,
            Obd2Request.CurrentData(FirstSupportPid),
            response => Obd2Parser.ParseSupportedPids(response, FirstSupportPid),
            ct).ConfigureAwait(false);
        if (support.Status != OperationStatus.Success || support.Data is null)
        {
            return new(
                support.Status, null, support.Message, support.ErrorCode, support.TimestampUtc, support.IsSimulated);
        }

        if (!support.Data.Contains(Obd2MonitorStatusParser.Pid))
        {
            return new(
                OperationStatus.Unsupported,
                null,
                "The ECU does not report monitor status.",
                "ParameterUnavailable",
                support.TimestampUtc,
                support.IsSimulated);
        }

        return await ExchangeAsync(
            ecuId,
            generation,
            Obd2Request.CurrentData(Obd2MonitorStatusParser.Pid),
            Obd2MonitorStatusParser.Parse,
            ct).ConfigureAwait(false);
    }

    private async Task<OperationResult<T>> ExchangeAsync<T>(
        string ecuId, long generation, byte[] request, Func<byte[], ParseResult<T>> parse, CancellationToken ct)
    {
        var sent = ecuId == DiagnosticService.Obd2EcuId
            ? await _connection.SendAsync(request, generation, ct).ConfigureAwait(false)
            : await _connection.SendToEcuAsync(ecuId, request, generation, ct).ConfigureAwait(false);
        if (sent.Status != OperationStatus.Success || sent.Data is null)
        {
            var status = sent.Status == OperationStatus.Success ? OperationStatus.InvalidResponse : sent.Status;
            return new OperationResult<T>(
                status, default, sent.Message, sent.ErrorCode, sent.TimestampUtc, sent.IsSimulated);
        }

        var parsed = parse(sent.Data);
        return new OperationResult<T>(
            parsed.Status, parsed.Value, parsed.Message, parsed.ErrorCode, sent.TimestampUtc, sent.IsSimulated);
    }
}
