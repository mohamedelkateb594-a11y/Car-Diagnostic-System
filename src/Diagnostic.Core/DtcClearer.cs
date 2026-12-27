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
/// Every call is written to the audit log: refusals, the request before it is sent, and the result. If the
/// request cannot be recorded it is not sent.
/// </remarks>
public sealed class DtcClearer
{
    public const string ConfirmationRequiredCode = "ConfirmationRequired";
    public const string AuditUnavailableCode = "AuditUnavailable";
    public const string AuditFunction = "ClearDtc";

    private readonly VciConnectionManager _connection;

    /// <param name="audit">Without one, entries are kept in memory only.</param>
    public DtcClearer(VciConnectionManager connection, IServiceAuditLog? audit = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
        Audit = audit ?? new InMemoryServiceAuditLog();
    }

    public IServiceAuditLog Audit { get; }

    /// <param name="confirmed">Must be true. The caller (the UI) is responsible for asking the user first.</param>
    public async Task<OperationResult<bool>> ClearAsync(bool confirmed, CancellationToken ct)
    {
        var operation = Guid.NewGuid();
        if (!confirmed)
        {
            // Nothing is sent either way, so a failing log does not change the answer.
            TryRecord(operation, ServiceAuditStage.Refused, OperationStatus.Failed, ConfirmationRequiredCode, LooksSimulated);
            return Results.Fail<bool>(
                OperationStatus.Failed,
                ConfirmationRequiredCode,
                "Clearing trouble codes was not confirmed, so nothing was sent.",
                _connection.Time,
                false);
        }

        if (!TryRecord(operation, ServiceAuditStage.Requested, null, null, LooksSimulated))
        {
            return Results.Fail<bool>(
                OperationStatus.Failed,
                AuditUnavailableCode,
                "The request could not be written to the audit log, so nothing was sent.",
                _connection.Time,
                LooksSimulated);
        }

        var result = await SendAsync(ct);
        if (TryRecord(operation, ServiceAuditStage.Completed, result.Status, result.ErrorCode, result.IsSimulated))
        {
            return result;
        }

        // The vehicle's answer stands: a log failure must not turn a done clear into a failed one.
        const string note = "The outcome could not be written to the audit log.";
        return result with { Message = result.Message is null ? note : $"{result.Message} {note}" };
    }

    private async Task<OperationResult<bool>> SendAsync(CancellationToken ct)
    {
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

    // Same temporary rule as the connection manager: a simulated adapter says SIMULATED in its display name.
    private bool LooksSimulated =>
        _connection.ConnectedAdapter?.DisplayName.Contains("SIMULATED", StringComparison.OrdinalIgnoreCase) == true;

    private bool TryRecord(
        Guid operation, ServiceAuditStage stage, OperationStatus? status, string? errorCode, bool simulated)
    {
        try
        {
            Audit.Record(new ServiceAuditEntry(
                operation,
                _connection.Time.GetUtcNow(),
                AuditFunction,
                stage,
                _connection.ConnectedAdapter?.AdapterId,
                simulated,
                status,
                errorCode));
            return true;
        }
        catch (Exception)
        {
            // Any failure of a caller-supplied log counts as "not recorded".
            return false;
        }
    }
}
