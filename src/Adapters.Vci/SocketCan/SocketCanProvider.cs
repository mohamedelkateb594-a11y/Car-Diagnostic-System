using Adapters.Abstractions;
using Diagnostic.Protocols;

namespace Adapters.Vci.SocketCan;

/// <summary>
/// Linux SocketCAN: every CAN interface the kernel exposes (type 280 in /sys/class/net) is a device. Any
/// adapter with a Linux driver (USB, PCIe, serial-line) shows up this way, whatever its maker. A virtual
/// interface (vcan) has no vehicle behind it and is reported as simulated; a physical one is reported as not
/// verified on hardware. Setting the bit rate and bringing the interface up is left to the system.
/// </summary>
public sealed class SocketCanProvider : IVciProvider
{
    public const string Id = "socketcan";

    // ARPHRD_CAN in the Linux headers (see SOURCES.md).
    private const string CanInterfaceType = "280";
    private const int InterfaceUpFlag = 0x1;

    private static readonly string[] Protocols = ["CAN 2.0A/B", "ISO 15765-2"];

    private readonly string _sysClassNet;
    private readonly bool _customPath;

    /// <param name="sysClassNetPath">Only for tests: a folder that looks like /sys/class/net.</param>
    public SocketCanProvider(string? sysClassNetPath = null)
    {
        _customPath = sysClassNetPath is not null;
        _sysClassNet = sysClassNetPath ?? "/sys/class/net";
    }

    public string ProviderId => Id;

    public string DisplayName => "Linux SocketCAN";

    public bool IsAvailableOnThisPlatform => _customPath || OperatingSystem.IsLinux();

    public async Task<IReadOnlyList<VciDeviceDescriptor>> DiscoverAsync(CancellationToken ct)
    {
        var devices = new List<VciDeviceDescriptor>();
        if (!Directory.Exists(_sysClassNet))
        {
            return devices;
        }

        foreach (var directory in Directory.EnumerateDirectories(_sysClassNet).OrderBy(d => d, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var typeFile = Path.Combine(directory, "type");
                if (!File.Exists(typeFile)
                    || (await File.ReadAllTextAsync(typeFile, ct).ConfigureAwait(false)).Trim() != CanInterfaceType)
                {
                    continue;
                }

                devices.Add(Describe(directory));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An interface that cannot be read is left out.
            }
        }

        return devices;
    }

    public IVciAdapter CreateAdapter(VciDeviceDescriptor device, VciConnectionSettings settings) =>
        CanVciAdapter.Create(device, settings, d => SocketCanChannel.Open(d.DeviceId));

    private static VciDeviceDescriptor Describe(string directory)
    {
        var name = Path.GetFileName(directory);
        var virtualInterface = IsVirtual(directory);
        var driver = DriverName(directory);
        var down = !IsUp(directory) ? ", interface down" : string.Empty;
        return virtualInterface
            ? new VciDeviceDescriptor(
                Id,
                name,
                $"virtual CAN {name} (SocketCAN{down})",
                "Unknown",
                "virtual CAN",
                "unknown",
                Protocols,
                VciVerificationLevel.Simulated)
            : new VciDeviceDescriptor(
                Id,
                name,
                $"{name} (SocketCAN, driver {driver ?? "unknown"}{down})",
                "Unknown",
                driver ?? "CAN interface",
                "unknown",
                Protocols,
                VciVerificationLevel.Unverified);
    }

    private static bool IsVirtual(string directory)
    {
        var target = new DirectoryInfo(directory).ResolveLinkTarget(true);
        var path = target?.FullName ?? Path.GetFullPath(directory);
        return path.Contains("/devices/virtual/", StringComparison.Ordinal);
    }

    private static string? DriverName(string directory)
    {
        var driver = Path.Combine(directory, "device", "driver");
        return Directory.Exists(driver) ? new DirectoryInfo(driver).ResolveLinkTarget(true)?.Name : null;
    }

    private static bool IsUp(string directory)
    {
        var flagsFile = Path.Combine(directory, "flags");
        if (!File.Exists(flagsFile))
        {
            return true;
        }

        var text = File.ReadAllText(flagsFile).Trim();
        return !text.StartsWith("0x", StringComparison.Ordinal)
            || !int.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var flags)
            || (flags & InterfaceUpFlag) != 0;
    }
}
