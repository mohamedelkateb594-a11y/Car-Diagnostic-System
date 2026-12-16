using Adapters.Vci.SocketCan;

namespace Adapters.Vci;

/// <summary>The providers this build knows. A new vendor or standard is added here and nowhere else.</summary>
public static class VciProviders
{
    /// <summary>
    /// Providers that can work on this operating system. Linux SocketCAN is the only one so far; J2534 and vendor
    /// SDK providers are not implemented (see README.md).
    /// </summary>
    public static IReadOnlyList<IVciProvider> Default() => [new SocketCanProvider()];

    public static VciDeviceRouter CreateDefaultRouter(VciConnectionSettings? settings = null) =>
        new(Default(), settings);
}
