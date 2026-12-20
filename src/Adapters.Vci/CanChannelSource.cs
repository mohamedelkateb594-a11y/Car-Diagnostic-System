using Diagnostic.Protocols;

namespace Adapters.Vci;

/// <summary>A CAN channel that a provider can open: a serial adapter, a Linux interface, a J2534 device.</summary>
/// <param name="Id">Stable and unique, for example socketcan:can0. It becomes the adapter id shown to the user.</param>
/// <param name="DisplayName">Contains SIMULATED when the channel is virtual.</param>
/// <param name="Open">Opens a new channel. The caller owns it and disposes it.</param>
public sealed record CanChannelSource(string Id, string DisplayName, Func<ICanChannel> Open, bool IsSimulated = false);

/// <summary>
/// Extension point for hardware families. A vendor SDK or a J2534 driver is added by implementing this and
/// an <see cref="ICanChannel"/> for it; nothing else in the diagnostic stack changes.
/// </summary>
public interface ICanChannelSourceProvider
{
    string Name { get; }

    /// <summary>Lists the channels that exist now. It opens nothing and sends nothing.</summary>
    IReadOnlyList<CanChannelSource> Enumerate();
}

/// <summary>Optional on a channel: false once the device or interface is gone.</summary>
public interface ICanChannelLinkState
{
    bool IsLinkUp { get; }
}
