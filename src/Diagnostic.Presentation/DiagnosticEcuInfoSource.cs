using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation;

/// <summary>
/// Reads ECU information from the engine through the shared contract
/// <see cref="IDiagnosticService.ReadEcuInfoAsync"/> and maps it to the rows of the ECU Information screen.
/// The mapping adds nothing: one row per entry, the entry's own status, value and raw value, and the overall
/// status, message, error code and simulation flag exactly as the engine returned them. Data stays null
/// exactly when the engine returned none (unknown session or ECU, cancelled, not connected, or a service that
/// does not implement the method, which answers Unsupported with the code NotImplemented).
/// </summary>
public sealed class DiagnosticEcuInfoSource : IEcuInfoSource
{
    private readonly IDiagnosticService _diagnostics;

    public DiagnosticEcuInfoSource(IDiagnosticService diagnostics)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    }

    public async Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(
        Guid sessionId, string ecuId, CancellationToken ct)
    {
        var result = await _diagnostics.ReadEcuInfoAsync(sessionId, ecuId, ct);

        IReadOnlyList<EcuInfoRow>? rows = result.Data is null
            ? null
            : result.Data.Entries.Select(ToRow).ToArray();

        return new OperationResult<IReadOnlyList<EcuInfoRow>>(
            result.Status,
            rows,
            result.Message,
            result.ErrorCode,
            result.TimestampUtc,
            result.IsSimulated);
    }

    private static EcuInfoRow ToRow(EcuInfoEntry entry) => new(
        entry.Field.ToString(),
        entry.Status,
        entry.Value,
        entry.RawValue,
        entry.Identifier,
        entry.Message);
}
