using Adapters.Vci.SocketCan;

namespace Adapters.Vci.Tests;

/// <summary>Discovery against a folder that imitates /sys/class/net (no kernel needed).</summary>
public class SocketCanProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cds-sysnet-" + Guid.NewGuid().ToString("N"));

    public SocketCanProviderTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    private void Interface(string name, string type, string flags, string? driver = null, bool virtualInterface = false)
    {
        var directory = Path.Combine(_root, name);
        if (virtualInterface)
        {
            var real = Path.Combine(_root, "..", "devices-" + Path.GetFileName(_root), "devices", "virtual", "net", name);
            Directory.CreateDirectory(real);
            File.WriteAllText(Path.Combine(real, "type"), type + "\n");
            File.WriteAllText(Path.Combine(real, "flags"), flags + "\n");
            Directory.CreateSymbolicLink(directory, real);
            return;
        }

        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "type"), type + "\n");
        File.WriteAllText(Path.Combine(directory, "flags"), flags + "\n");
        if (driver is not null)
        {
            var driverDirectory = Path.Combine(_root, "drivers", driver);
            Directory.CreateDirectory(driverDirectory);
            Directory.CreateDirectory(Path.Combine(directory, "device"));
            Directory.CreateSymbolicLink(Path.Combine(directory, "device", "driver"), driverDirectory);
        }
    }

    [Fact]
    public async Task Only_can_interfaces_are_devices_and_a_physical_one_is_unverified()
    {
        Interface("eth0", "1", "0x1003");
        Interface("can0", "280", "0x1091", driver: "gs_usb");
        var devices = await new SocketCanProvider(_root).DiscoverAsync(CancellationToken.None);

        var device = Assert.Single(devices);
        Assert.Equal("socketcan:can0", device.AdapterId);
        Assert.Equal(VciVerificationLevel.Unverified, device.Verification);
        Assert.Equal("gs_usb", device.Model);
        Assert.Equal("Unknown", device.Manufacturer);
        Assert.False(device.IsSimulated);
        Assert.Contains("not verified on hardware", device.ToAdapterInfo().DisplayName);
        Assert.DoesNotContain("interface down", device.DisplayName);
    }

    [Fact]
    public async Task An_interface_that_is_down_says_so()
    {
        Interface("can1", "280", "0x1090");

        var device = Assert.Single(await new SocketCanProvider(_root).DiscoverAsync(CancellationToken.None));

        Assert.Contains("interface down", device.DisplayName);
        Assert.Equal("CAN interface", device.Model);
    }

    [Fact]
    public async Task A_virtual_interface_is_simulated()
    {
        Interface("vcan0", "280", "0x1091", virtualInterface: true);

        var device = Assert.Single(await new SocketCanProvider(_root).DiscoverAsync(CancellationToken.None));

        Assert.Equal(VciVerificationLevel.Simulated, device.Verification);
        Assert.True(device.IsSimulated);
        Assert.StartsWith("SIMULATED", device.ToAdapterInfo().DisplayName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_folder_means_no_devices()
    {
        var devices = await new SocketCanProvider(Path.Combine(_root, "absent")).DiscoverAsync(CancellationToken.None);

        Assert.Empty(devices);
    }
}
