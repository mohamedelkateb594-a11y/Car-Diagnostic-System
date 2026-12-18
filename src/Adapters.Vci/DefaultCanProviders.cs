using Adapters.Vci.J2534;

namespace Adapters.Vci;

/// <summary>The hardware families this build knows. A provider that does not apply to this system lists nothing.</summary>
public static class DefaultCanProviders
{
    /// <summary>Linux SocketCAN and Windows J2534. Hand the result to <see cref="AutoCanVciAdapter"/>.</summary>
    public static IReadOnlyList<ICanChannelSourceProvider> Create(J2534Options? j2534 = null) =>
        [new SocketCanProvider(), new J2534Provider(options: j2534), new SlcanProvider()];
}
