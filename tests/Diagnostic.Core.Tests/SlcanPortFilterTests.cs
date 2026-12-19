using Adapters.Vci;

namespace Diagnostic.Core.Tests;

public class SlcanPortFilterTests
{
    [Theory]
    [InlineData("COM3")]
    [InlineData("com12")]
    [InlineData("\\\\.\\COM15")]
    [InlineData("/dev/ttyUSB0")]
    [InlineData("/dev/ttyACM1")]
    [InlineData("ttyUSB2")]
    [InlineData("/dev/cu.usbmodem1101")]
    [InlineData("/dev/cu.usbserial-A50285BI")]
    public void Usb_serial_ports_are_candidates(string name) =>
        Assert.True(SlcanPortFilter.IsCandidate(name));

    [Theory]
    [InlineData("/dev/ttyS0")]
    [InlineData("/dev/ttyS31")]
    [InlineData("/dev/ttyAMA0")]
    [InlineData("/dev/ttyUSB")]
    [InlineData("/dev/ttyUSBx")]
    [InlineData("/dev/tty")]
    [InlineData("/dev/rfcomm0")]
    [InlineData("/dev/cu.Bluetooth-Incoming-Port")]
    [InlineData("/dev/cu.usbmodem")]
    [InlineData("COM")]
    [InlineData("COMX")]
    [InlineData("LPT1")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Other_ports_are_not_candidates(string? name) =>
        Assert.False(SlcanPortFilter.IsCandidate(name));

    [Fact]
    public void The_provider_lists_only_usb_serial_ports()
    {
        var provider = new SlcanProvider(() =>
            ["/dev/ttyS0", "/dev/ttyUSB1", "/dev/ttyS1", "/dev/ttyACM0", "/dev/ttyUSB1", "COM5", "", "/dev/rfcomm0"]);

        var ids = provider.Enumerate().Select(source => source.Id).ToArray();

        Assert.Equal(new[] { "slcan:/dev/ttyACM0", "slcan:/dev/ttyUSB1", "slcan:COM5" }, ids);
    }

    [Fact]
    public void A_machine_with_only_phantom_uarts_lists_nothing()
    {
        var provider = new SlcanProvider(() => ["/dev/ttyS0", "/dev/ttyS1", "/dev/ttyS2", "/dev/ttyS3"]);

        Assert.Empty(provider.Enumerate());
    }
}
