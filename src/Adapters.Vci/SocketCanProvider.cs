namespace Adapters.Vci;

/// <summary>Lists the CAN interfaces of a Linux system (real hardware and virtual vcan).</summary>
/// <param name="sysNetPath">Only for tests; null means /sys/class/net.</param>
public sealed class SocketCanProvider(string? sysNetPath = null) : ICanChannelSourceProvider
{
    // ARPHRD_CAN in the kernel headers: the type of a CAN interface.
    private const string CanInterfaceType = "280";

    public string Name => "SocketCAN";

    public IReadOnlyList<CanChannelSource> Enumerate()
    {
        if (sysNetPath is null && !OperatingSystem.IsLinux())
        {
            return [];
        }

        var root = sysNetPath ?? "/sys/class/net";
        try
        {
            return Directory.EnumerateDirectories(root)
                .Where(dir => IsCanInterface(dir))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.Ordinal)
                .Select(name =>
                {
                    var virtualBus = name.StartsWith("vcan", StringComparison.Ordinal);
                    return new CanChannelSource(
                        $"socketcan:{name}",
                        virtualBus ? $"SIMULATED SocketCAN {name}" : $"SocketCAN {name}",
                        () => new SocketCanChannel(name),
                        virtualBus);
                })
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsCanInterface(string directory)
    {
        var typeFile = Path.Combine(directory, "type");
        return File.Exists(typeFile) && File.ReadAllText(typeFile).Trim() == CanInterfaceType;
    }
}
