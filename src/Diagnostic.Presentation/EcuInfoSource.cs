using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation;

/// <summary>
/// What the ECU Information screen needs from the engine, expressed in screen terms.
/// The engine implementation is <see cref="DiagnosticEcuInfoSource"/>, which maps
/// IDiagnosticService.ReadEcuInfoAsync (shared contract, PR #15) to <see cref="EcuInfoRow"/>.
/// Data is null exactly when the engine returns no data (unknown session or ECU, cancelled, not connected).
/// </summary>
public interface IEcuInfoSource
{
    Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(
        Guid sessionId, string ecuId, CancellationToken ct);
}
