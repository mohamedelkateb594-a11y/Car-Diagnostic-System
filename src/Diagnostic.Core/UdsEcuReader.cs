using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core;

/// <summary>
/// Read-only UDS requests (0x22, 0x19 01/02, 0x3E) sent to the generic ECU (<see cref="DiagnosticService.Obd2EcuId"/>)
/// or to one readable discovered ECU. <see cref="UdsReader"/> keeps sending to the generic ECU only. Not part of
/// the shared contracts. No session control, security access or state-changing service is offered.
/// </summary>
/// <remarks>
/// TEMPORARY DECISION: a discovered ECU is addressed with the same physical request identifier the OBD-II reads use
/// (7E0 to 7E7, or 18DAxxF1). Not verified that real ECUs answer UDS on those identifiers. An id the adapter cannot
/// address is <c>UnknownEcu</c> and nothing is sent. A negative response is never success.
/// </remarks>
public sealed class UdsEcuReader
{
    private readonly VciConnectionManager _connection;

    public UdsEcuReader(VciConnectionManager connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
    }

    /// <summary>The identifier must come from a verified vehicle definition.</summary>
    public Task<OperationResult<byte[]>> ReadDataByIdentifierAsync(
        string ecuId, ushort identifier, CancellationToken ct) =>
        EcuExchange.ExchangeAsync(
            _connection,
            ecuId,
            UdsRequest.ReadDataByIdentifier(identifier),
            response => UdsParser.ParseDataByIdentifier(response, identifier),
            ct);

    public Task<OperationResult<UdsDtcCount>> CountDtcsByStatusMaskAsync(
        string ecuId, byte statusMask, CancellationToken ct) =>
        EcuExchange.ExchangeAsync(
            _connection, ecuId, UdsRequest.CountDtcsByStatusMask(statusMask), UdsParser.ParseDtcCountByStatusMask, ct);

    public Task<OperationResult<IReadOnlyList<UdsDtc>>> ReadDtcsByStatusMaskAsync(
        string ecuId, byte statusMask, CancellationToken ct) =>
        EcuExchange.ExchangeAsync(
            _connection, ecuId, UdsRequest.ReadDtcsByStatusMask(statusMask), UdsParser.ParseDtcsByStatusMask, ct);

    /// <summary>Sends 3E 00. Success means the ECU answered; nothing about the active session.</summary>
    public Task<OperationResult<bool>> TesterPresentAsync(string ecuId, CancellationToken ct) =>
        EcuExchange.ExchangeAsync(_connection, ecuId, UdsRequest.TesterPresent(), UdsParser.ParseTesterPresent, ct);
}
