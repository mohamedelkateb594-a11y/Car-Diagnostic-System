using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation;

/// <summary>
/// What the ECU Information screen needs from the engine, expressed in screen terms.
/// Data is null exactly when the engine returns no data (unknown session or ECU, cancelled, not connected).
/// </summary>
public interface IEcuInfoSource
{
    Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(
        Guid sessionId, string ecuId, CancellationToken ct);
}

/// <summary>
/// Adapter over the approved contract <see cref="IDiagnosticService.ReadEcuInfoAsync"/>.
/// It only converts: every status, message, error code, timestamp and simulation flag is passed through
/// unchanged, and no value is added, defaulted or rewritten. A service that does not implement the
/// method answers Unsupported (contract default), and that is what the screen shows.
/// </summary>
public sealed class DiagnosticServiceEcuInfoSource : IEcuInfoSource
{
    private readonly IDiagnosticService _diagnostics;

    public DiagnosticServiceEcuInfoSource(IDiagnosticService diagnostics)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    }

    public async Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(
        Guid sessionId, string ecuId, CancellationToken ct)
    {
        var result = await _diagnostics.ReadEcuInfoAsync(sessionId, ecuId, ct);

        IReadOnlyList<EcuInfoRow>? rows = result.Data?.Entries
            .Select(entry => new EcuInfoRow(
                entry.Field.ToString(),
                entry.Status,
                entry.Value,
                entry.RawValue,
                entry.Identifier,
                entry.Message))
            .ToList();

        return new OperationResult<IReadOnlyList<EcuInfoRow>>(
            result.Status,
            rows,
            result.Message,
            result.ErrorCode,
            result.TimestampUtc,
            result.IsSimulated);
    }
}

/// <summary>
/// Source for a build that has no engine behind ECU information. It reads nothing and says so;
/// it never invents a value.
/// </summary>
public sealed class UnavailableEcuInfoSource : IEcuInfoSource
{
    public const string ErrorCode = "EcuInfoNotConnected";

    public Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(
        Guid sessionId, string ecuId, CancellationToken ct)
        => Task.FromResult(new OperationResult<IReadOnlyList<EcuInfoRow>>(
            OperationStatus.Unsupported,
            null,
            "Reading ECU information is not connected to an engine.",
            ErrorCode,
            DateTimeOffset.UtcNow,
            false));
}
