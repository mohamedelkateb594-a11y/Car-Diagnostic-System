using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core;

/// <summary>
/// Reads the permanent trouble codes (OBD-II service 0A) of the generic ECU or of one readable discovered ECU.
/// Not part of the shared contracts or <see cref="IDiagnosticService"/>. Read-only.
/// </summary>
/// <remarks>
/// UNVERIFIED: the layout of the 4A answer is assumed to equal the 43 layout and was checked against no standard
/// and no real ECU (see src/Diagnostic.Protocols/Obd2/SOURCES.md). The console scanner and the UI therefore do
/// not show these codes; do not present the result to a user as reliable until that is settled.
/// Many vehicles do not offer the service; that is <c>Unsupported</c>, never an empty list. An empty list with
/// <c>Success</c> means that the ECU answered with no permanent code.
/// </remarks>
public sealed class PermanentDtcReader
{
    private readonly VciConnectionManager _connection;

    public PermanentDtcReader(VciConnectionManager connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
    }

    /// <param name="ecuId"><see cref="DiagnosticService.Obd2EcuId"/> or the id of a readable discovered ECU.</param>
    public Task<OperationResult<IReadOnlyList<string>>> ReadAsync(string ecuId, CancellationToken ct) =>
        EcuExchange.ExchangeAsync(
            _connection, ecuId, Obd2PermanentDtcs.Request(), Obd2PermanentDtcs.ParseResponse, ct);
}
