using Contracts;
using Diagnostic.Presentation.Services;

namespace Diagnostic.Desktop.Services;

/// <summary>
/// The clear service for a backend that cannot clear codes (today: the simulated engine, whose adapters deliberately
/// answer "service not supported"). It sends nothing and always answers <see cref="OperationStatus.Unsupported"/>, so the
/// screen can never show a made-up "codes cleared". SWAP POINT: when a real engine with a clear operation is registered
/// in <c>ServiceRegistration</c>, register an <see cref="IDtcClearService"/> over it instead of this one.
/// </summary>
public sealed class UnavailableDtcClearService : IDtcClearService
{
    public Task<OperationResult<bool>> ClearAsync(bool confirmed, CancellationToken cancellationToken)
        => Task.FromResult(new OperationResult<bool>(
            OperationStatus.Unsupported,
            Data: false,
            Message: null,
            ErrorCode: "CLEAR_NOT_AVAILABLE",
            TimestampUtc: DateTimeOffset.UtcNow,
            IsSimulated: true));
}
