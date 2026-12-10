using Contracts;

namespace Adapters.Abstractions;

/// <summary>
/// Optional capability of an <see cref="IVciAdapter"/>: finding the ECUs that answer a functional request.
/// An adapter that does not implement it is reported as not able to discover ECUs. The caller must not
/// use the adapter for anything else while this call runs; <c>VciConnectionManager</c> guarantees that.
/// </summary>
public interface IEcuDiscoveryAdapter
{
    /// <summary>
    /// Sends one read-only request and listens for <paramref name="listenWindow"/>. Success or
    /// PartialSuccess carry the ECUs that answered; any other status carries none.
    /// </summary>
    Task<OperationResult<IReadOnlyList<DiscoveredEcu>>> DiscoverEcusAsync(
        TimeSpan listenWindow, CancellationToken ct);
}
