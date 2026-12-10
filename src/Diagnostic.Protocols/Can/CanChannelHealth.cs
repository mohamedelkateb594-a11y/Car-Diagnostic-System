using System.Runtime.CompilerServices;

namespace Diagnostic.Protocols;

/// <summary>
/// Remembers channels that did not end a cancelled read. Such a channel may still hold a reader that
/// takes the next frame, so it is retired: <see cref="IsoTpTransport"/> and <see cref="Obd2CanEcuDiscovery"/>
/// refuse to use it, and its owner must open a new channel.
/// </summary>
public static class CanChannelHealth
{
    internal const string RetiredMessage =
        "The CAN channel did not end a cancelled read and can no longer be used; open a new channel.";

    private static readonly ConditionalWeakTable<ICanChannel, object> Retired = new();
    private static readonly object Marker = new();

    /// <summary>True when the channel did not end a cancelled read within the grace period.</summary>
    public static bool IsRetired(ICanChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return Retired.TryGetValue(channel, out _);
    }

    internal static void Retire(ICanChannel channel) => Retired.AddOrUpdate(channel, Marker);
}
