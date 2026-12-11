using Contracts;

namespace Diagnostic.Presentation;

/// <summary>
/// Outcome of loading the vehicle definition data at application start. When it is not loaded, screens say that
/// vehicle data is unavailable and show <see cref="ErrorCode"/> and <see cref="Message"/>; they never substitute data.
/// </summary>
public sealed record VehicleDataLoadStatus(bool IsLoaded, string? ErrorCode, string? Message)
{
    public static VehicleDataLoadStatus Loaded { get; } = new(true, null, null);

    public static VehicleDataLoadStatus Failed(string errorCode, string? message) => new(false, errorCode, message);

    /// <summary>Success only when the load succeeded AND a reader is actually available.</summary>
    public static VehicleDataLoadStatus From<T>(OperationResult<T> result, bool readerAvailable)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Status == OperationStatus.Success && readerAvailable
            ? Loaded
            : Failed(result.ErrorCode ?? "DB_UNKNOWN", result.Message);
    }
}
