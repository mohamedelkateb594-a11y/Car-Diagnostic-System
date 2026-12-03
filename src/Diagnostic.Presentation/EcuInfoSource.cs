using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation;

/// <summary>
/// What the ECU Information screen needs from the engine, expressed in screen terms.
/// TEMPORARY SEAM (Developer C): the shared contract for ECU information (IDiagnosticService.ReadEcuInfoAsync,
/// PR #15) is not approved or merged yet, so the screen does not reference it. After approval a small adapter
/// maps EcuInfo to <see cref="EcuInfoRow"/> and replaces <see cref="UnavailableEcuInfoSource"/> in the DI registration.
/// Data is null exactly when the engine returns no data (unknown session or ECU, cancelled, not connected).
/// </summary>
public interface IEcuInfoSource
{
    Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(
        Guid sessionId, string ecuId, CancellationToken ct);
}

/// <summary>
/// Default source until the contract is approved. It reads nothing and says so; it never invents a value.
/// </summary>
public sealed class UnavailableEcuInfoSource : IEcuInfoSource
{
    public const string ErrorCode = "EcuInfoNotConnected";

    public Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(
        Guid sessionId, string ecuId, CancellationToken ct)
        => Task.FromResult(new OperationResult<IReadOnlyList<EcuInfoRow>>(
            OperationStatus.Unsupported,
            null,
            "Reading ECU information is not connected to the engine yet (waiting for the approved contract).",
            ErrorCode,
            DateTimeOffset.UtcNow,
            false));
}
