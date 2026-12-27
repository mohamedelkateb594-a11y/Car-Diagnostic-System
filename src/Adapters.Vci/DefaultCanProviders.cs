using Adapters.Slcan;
using Adapters.Vci.J2534;

namespace Adapters.Vci;

/// <summary>The hardware families this build knows. A provider that does not apply to this system lists nothing.</summary>
public static class DefaultCanProviders
{
    /// <summary>
    /// Linux SocketCAN, Windows J2534 and serial SLCAN. Hand the result to <see cref="AutoCanVciAdapter"/>.
    /// The bit rates apply to J2534 and SLCAN; SocketCAN takes it from the system.
    /// </summary>
    public static IReadOnlyList<ICanChannelSourceProvider> Create(
        J2534Options? j2534 = null,
        SlcanBitrate slcanBitrate = SlcanBitrate.Kbps500,
        CanHardwareSeams? seams = null) =>
    [
        new SocketCanProvider(),
        new J2534Provider(seams?.J2534Catalog, seams?.LoadJ2534, j2534),
        new SlcanProvider(seams?.SerialPorts, slcanBitrate, seams?.OpenSlcan),
    ];
}
