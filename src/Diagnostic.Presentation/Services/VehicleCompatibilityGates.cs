using Contracts;
using Diagnostic.Core;
using VehicleData;

namespace Diagnostic.Presentation.Services;

/// <summary>Blocks functions while the hand-picked reference vehicle is a user-imported (identity only) record.</summary>
public sealed class ReferenceVehicleCompatibility : IDiagnosticCompatibility
{
    public const string ImportedReason =
        "The selected vehicle was imported by the user. It is identification data only: there is no trusted "
        + "compatibility profile for diagnostic or service functions.";

    private readonly AppSession _session;

    public ReferenceVehicleCompatibility(AppSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    public string? BlockReason =>
        DiagnosticCompatibility.IsIdentityOnly(_session.ReferenceVehicle?.SourceId) ? ImportedReason : null;
}

/// <summary>Applies the same refusal to Clear DTC, which is outside IDiagnosticService.</summary>
public sealed class CompatibilityGatedDtcClearService : IDtcClearService
{
    private readonly IDtcClearService _inner;
    private readonly IDiagnosticCompatibility _compatibility;

    public CompatibilityGatedDtcClearService(IDtcClearService inner, IDiagnosticCompatibility compatibility)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(compatibility);
        _inner = inner;
        _compatibility = compatibility;
    }

    public Task<OperationResult<bool>> ClearAsync(bool confirmed, CancellationToken cancellationToken) =>
        _compatibility.BlockReason is { } reason
            ? Task.FromResult(CompatibilityGatedDiagnosticService.Refused<bool>(reason))
            : _inner.ClearAsync(confirmed, cancellationToken);
}

/// <summary>Applies the same refusal to the supported-parameters query, which is outside IDiagnosticService.</summary>
public sealed class CompatibilityGatedLiveParameterSource : ILiveParameterSource
{
    private readonly ILiveParameterSource _inner;
    private readonly IDiagnosticCompatibility _compatibility;

    public CompatibilityGatedLiveParameterSource(ILiveParameterSource inner, IDiagnosticCompatibility compatibility)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(compatibility);
        _inner = inner;
        _compatibility = compatibility;
    }

    public Task<OperationResult<IReadOnlyList<LiveParameterInfo>>> GetSupportedAsync(
        Guid sessionId, string ecuId, CancellationToken ct) =>
        _compatibility.BlockReason is { } reason
            ? Task.FromResult(CompatibilityGatedDiagnosticService.Refused<IReadOnlyList<LiveParameterInfo>>(reason))
            : _inner.GetSupportedAsync(sessionId, ecuId, ct);
}
