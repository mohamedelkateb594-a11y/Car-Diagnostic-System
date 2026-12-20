using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core;

/// <summary>
/// One request to the generic ECU (<see cref="DiagnosticService.Obd2EcuId"/>) or to a readable discovered ECU, over the
/// shared connection. Same rules as <see cref="DiagnosticService"/>: an unknown ECU id is <c>UnknownEcu</c>, a
/// negative response is never success.
/// </summary>
internal static class EcuExchange
{
    public const string UnknownEcuCode = "UnknownEcu";

    public static bool IsReadable(VciConnectionManager connection, string? ecuId) =>
        ecuId == DiagnosticService.Obd2EcuId || connection.CanAddress(ecuId);

    public static async Task<OperationResult<T>> ExchangeAsync<T>(
        VciConnectionManager connection,
        string ecuId,
        byte[] request,
        Func<byte[], ParseResult<T>> parse,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(parse);

        if (!IsReadable(connection, ecuId))
        {
            return Results.Fail<T>(
                OperationStatus.Unsupported,
                UnknownEcuCode,
                $"Use '{DiagnosticService.Obd2EcuId}' or the id of a readable discovered ECU.",
                connection.Time,
                false);
        }

        var generation = connection.Generation;
        var sent = ecuId == DiagnosticService.Obd2EcuId
            ? await connection.SendAsync(request, generation, ct).ConfigureAwait(false)
            : await connection.SendToEcuAsync(ecuId, request, generation, ct).ConfigureAwait(false);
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
