using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core;

/// <summary>
/// Clears stored trouble codes (OBD-II service 04) over the current connection. Not part of the shared
/// contracts or <see cref="IDiagnosticService"/>: the contract has no clear operation (PR #1, B5).
/// </summary>
/// <remarks>
/// This changes the vehicle. The caller must confirm explicitly; without confirmation nothing is sent.
/// A success only means that the ECU answered 44: read the codes again to see the result. Whether the engine
/// has to be off, and which other stored values the ECU resets, was not verified (see SOURCES.md).
/// </remarks>
public sealed class DtcClearer
{
    public const string ConfirmationRequiredCode = "ConfirmationRequired";

    private readonly VciConnectionManager _connection;

    public DtcClearer(VciConnectionManager connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
    }

    /// <param name="confirmed">Must be true. The caller (the UI) is responsible for asking the user first.</param>
    public async Task<OperationResult<bool>> ClearAsync(bool confirmed, CancellationToken ct)
    {
        if (!confirmed)
        {
            return Results.Fail<bool>(
                OperationStatus.Failed,
                ConfirmationRequiredCode,
                "Clearing trouble codes was not confirmed, so nothing was sent.",
                _connection.Time,
                false);
        }

        var sent = await _connection.SendAsync(Obd2ClearDtcs.Request(), _connection.Generation, ct);
        if (sent.Status != OperationStatus.Success || sent.Data is null)
        {
            var status = sent.Status == OperationStatus.Success ? OperationStatus.InvalidResponse : sent.Status;
            return new OperationResult<bool>(
                status, false, sent.Message, sent.ErrorCode, sent.TimestampUtc, sent.IsSimulated);
        }

        var parsed = Obd2ClearDtcs.ParseResponse(sent.Data);
        return new OperationResult<bool>(
            parsed.Status, parsed.Value, parsed.Message, parsed.ErrorCode, sent.TimestampUtc, sent.IsSimulated);
    }
}
