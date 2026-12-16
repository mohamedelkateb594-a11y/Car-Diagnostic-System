using Adapters.IsoTp;
using Diagnostic.Protocols;

namespace Adapters.Vci;

/// <summary>
/// Turns any device that gives raw CAN frames into a full adapter: ISO-TP, ECU discovery and per-ECU
/// addressing come from <see cref="IsoTpVciAdapter"/>. A provider for a frame-level device only has to supply
/// the channel.
/// </summary>
public static class CanVciAdapter
{
    /// <param name="openChannel">
    /// Opens the channel when the adapter connects. It is called from the connect call and should return quickly;
    /// a slow open must move its own work to another thread. A disposable channel is disposed on disconnect.
    /// </param>
    public static IsoTpVciAdapter Create(
        VciDeviceDescriptor device,
        VciConnectionSettings settings,
        Func<VciDeviceDescriptor, ICanChannel> openChannel,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(openChannel);
        return new IsoTpVciAdapter(
            device.ToAdapterInfo(),
            () => openChannel(device),
            settings.ToIsoTpOptions(),
            device.IsSimulated,
            timeProvider);
    }
}
