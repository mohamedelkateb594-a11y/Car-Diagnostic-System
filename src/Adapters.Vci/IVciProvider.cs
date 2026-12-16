using Adapters.Abstractions;

namespace Adapters.Vci;

/// <summary>
/// One family of devices (a vendor SDK, an operating-system interface, a standard such as J2534). A provider
/// finds its devices and builds an <see cref="IVciAdapter"/> for one of them; <see cref="VciDeviceRouter"/>
/// combines any number of providers behind a single adapter for the Core.
/// </summary>
public interface IVciProvider
{
    /// <summary>Short stable id, lower case, no colon. It is the first part of every adapter id.</summary>
    string ProviderId { get; }

    string DisplayName { get; }

    /// <summary>False when the provider cannot work on this operating system. It is then skipped.</summary>
    bool IsAvailableOnThisPlatform { get; }

    /// <summary>
    /// Lists the devices that are present now. It must not open or change a device. A device that cannot be
    /// read is left out. Descriptors must carry this provider's id.
    /// </summary>
    Task<IReadOnlyList<VciDeviceDescriptor>> DiscoverAsync(CancellationToken ct);

    /// <summary>
    /// Builds an adapter that is not connected yet. Its DiscoverAsync lists this device only, and its
    /// ConnectAsync opens it. An adapter that can discover ECUs or address single ECUs should also implement
    /// <see cref="IEcuDiscoveryAdapter"/> and <see cref="IEcuAddressingAdapter"/>.
    /// </summary>
    IVciAdapter CreateAdapter(VciDeviceDescriptor device, VciConnectionSettings settings);
}
