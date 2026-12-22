using Contracts;

namespace Diagnostic.Presentation.Services;

public sealed record LiveParameterInfo(string ParameterId, string Name, string Unit);

/// <summary>
/// Lists the live data parameters an ECU supports. Temporary adapter: this call is not part of the shared
/// IDiagnosticService contract. Replace it if the contract gains the call.
/// </summary>
public interface ILiveParameterSource
{
    Task<OperationResult<IReadOnlyList<LiveParameterInfo>>> GetSupportedAsync(
        Guid sessionId, string ecuId, CancellationToken ct);
}
