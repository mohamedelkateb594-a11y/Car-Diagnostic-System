using Contracts;

namespace Adapters.Abstractions;

/// <summary>
/// Optional capability of an <see cref="IVciAdapter"/>: sending a request to one discovered ECU. The caller
/// must not use the adapter for anything else while a call runs; <c>VciConnectionManager</c> guarantees that.
/// </summary>
public interface IEcuAddressingAdapter : IEcuDiscoveryAdapter
{
    /// <summary>True when <paramref name="ecuId"/> is an id this adapter can address on its bus.</summary>
    bool CanAddress(string ecuId);

    /// <summary>Like <see cref="IVciAdapter.SendAsync"/>, but only to the given ECU.</summary>
    Task<OperationResult<byte[]>> SendToEcuAsync(
        string ecuId, byte[] request, TimeSpan timeout, CancellationToken ct);
}
