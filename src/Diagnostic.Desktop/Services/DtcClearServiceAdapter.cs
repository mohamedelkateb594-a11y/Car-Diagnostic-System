using Contracts;
using Diagnostic.Core;
using Diagnostic.Presentation.Services;

namespace Diagnostic.Desktop.Services;

/// <summary>
/// Adapts Developer A's Core Clear DTC implementation to the presentation contract.
/// The supplied clearer must share the same VciConnectionManager as IDiagnosticService.
/// </summary>
public sealed class DtcClearServiceAdapter : IDtcClearService
{
    private readonly DtcClearer _clearer;

    public DtcClearServiceAdapter(DtcClearer clearer)
    {
        ArgumentNullException.ThrowIfNull(clearer);
        _clearer = clearer;
    }

    public Task<OperationResult<bool>> ClearAsync(bool confirmed, CancellationToken cancellationToken)
        => _clearer.ClearAsync(confirmed, cancellationToken);
}
