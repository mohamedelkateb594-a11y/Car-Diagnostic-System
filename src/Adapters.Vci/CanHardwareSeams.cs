using Adapters.Slcan;
using Adapters.Vci.J2534;

namespace Adapters.Vci;

/// <summary>
/// Replaces the points where <see cref="DefaultCanProviders"/> touches the operating system, so tests can check
/// what reaches a driver or a serial adapter. A null member means the real one.
/// </summary>
public sealed record CanHardwareSeams(
    IJ2534DeviceCatalog? J2534Catalog = null,
    Func<string, IJ2534Api>? LoadJ2534 = null,
    Func<string[]>? SerialPorts = null,
    Func<string, SlcanBitrate, SlcanCanChannel>? OpenSlcan = null);
