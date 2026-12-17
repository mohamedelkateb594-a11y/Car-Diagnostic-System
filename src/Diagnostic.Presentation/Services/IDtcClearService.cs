using Contracts;

namespace Diagnostic.Presentation.Services;

/// <summary>
/// Clears the stored fault codes in the vehicle (OBD-II service 04). Lives outside <c>IDiagnosticService</c> because the
/// approved contract has no clear operation. The implementation must send nothing unless <c>confirmed</c> is true, and
/// must answer <see cref="OperationStatus.Unsupported"/> (never a fake success) when the connected engine cannot do it.
/// <c>Success</c> only means the ECU accepted the request: the caller has to read the codes again to see the result.
/// </summary>
public interface IDtcClearService
{
    Task<OperationResult<bool>> ClearAsync(bool confirmed, CancellationToken cancellationToken);
}
