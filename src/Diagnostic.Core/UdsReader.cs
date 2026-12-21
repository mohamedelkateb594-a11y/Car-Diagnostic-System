using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core;

/// <summary>
/// Read-only UDS requests over the current connection. Not part of the shared contracts.
/// No security access or state-changing service is offered; the only session service is the default session.
/// </summary>
public sealed class UdsReader
{
    private readonly VciConnectionManager _connection;

    public UdsReader(VciConnectionManager connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
    }

    /// <summary>The identifier must come from a verified vehicle definition.</summary>
    public Task<OperationResult<byte[]>> ReadDataByIdentifierAsync(ushort identifier, CancellationToken ct) =>
        ExchangeAsync(
            UdsRequest.ReadDataByIdentifier(identifier),
            response => UdsParser.ParseDataByIdentifier(response, identifier),
            ct);

    /// <summary>Number of trouble codes that match the status mask, without reading the codes.</summary>
    public Task<OperationResult<UdsDtcCount>> CountDtcsByStatusMaskAsync(byte statusMask, CancellationToken ct) =>
        ExchangeAsync(UdsRequest.CountDtcsByStatusMask(statusMask), UdsParser.ParseDtcCountByStatusMask, ct);

    public Task<OperationResult<IReadOnlyList<UdsDtc>>> ReadDtcsByStatusMaskAsync(
        byte statusMask, CancellationToken ct) =>
        ExchangeAsync(UdsRequest.ReadDtcsByStatusMask(statusMask), UdsParser.ParseDtcsByStatusMask, ct);

    /// <summary>
    /// Sends <c>10 01</c> (default session) and returns the timing fields of the answer as received. This can end
    /// another session the ECU is in, so call it only when that is intended. The result says nothing else about
    /// the ECU state.
    /// </summary>
    public Task<OperationResult<UdsSessionInfo>> StartDefaultSessionAsync(CancellationToken ct) =>
        ExchangeAsync(UdsSessionControl.StartDefaultSession(), UdsSessionControl.ParseDefaultSessionResponse, ct);

    /// <summary>
    /// Sends TesterPresent (3E 00) and expects 7E 00. It goes through the same serialized connection as every
    /// other request, so it never overlaps another exchange. Success means the ECU answered; it says nothing
    /// about which diagnostic session is active.
    /// </summary>
    public Task<OperationResult<bool>> TesterPresentAsync(CancellationToken ct) =>
        ExchangeAsync(UdsRequest.TesterPresent(), UdsParser.ParseTesterPresent, ct);

    private async Task<OperationResult<T>> ExchangeAsync<T>(
        byte[] request, Func<byte[], ParseResult<T>> parse, CancellationToken ct)
    {
        var sent = await _connection.SendAsync(request, _connection.Generation, ct);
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
