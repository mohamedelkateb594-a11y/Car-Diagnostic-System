using Diagnostic.Cli;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: the console scanner over the SIMULATED Mock VCI devices. No device or vehicle is involved.</summary>
public class CliTests
{
    private static async Task<(int Code, string Text)> RunAsync(string[] args)
    {
        var output = new StringWriter();
        var code = await CliRunner.RunAsync(args, output, CancellationToken.None);
        return (code, output.ToString());
    }

    [Fact]
    public async Task Simulate_lists_every_ecu_with_its_codes_and_live_data_and_says_it_is_simulated()
    {
        var (code, text) = await RunAsync(["--simulate"]);

        Assert.Equal(0, code);
        Assert.Contains("SIMULATED", text, StringComparison.Ordinal);
        Assert.Contains("VIN: TESTVEH0123456789", text, StringComparison.Ordinal);
        Assert.Contains("== ECU can:7E8", text, StringComparison.Ordinal);
        Assert.Contains("P0133", text, StringComparison.Ordinal);
        Assert.Contains("P0700", text, StringComparison.Ordinal);
        Assert.Contains("rpm", text, StringComparison.Ordinal);
        Assert.Contains("== ECU can:7EA", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Simulate_reports_permanent_codes_for_each_answering_ecu_without_inventing_any()
    {
        var (code, text) = await RunAsync(["--simulate"]);

        Assert.Equal(0, code);
        Assert.Contains("Permanent codes", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" permanent\n", text.Replace("\r\n", "\n"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Devices_lists_the_simulated_mock_devices()
    {
        var (code, text) = await RunAsync(["--devices"]);

        Assert.Equal(0, code);
        Assert.Contains("mock:vehicle", text, StringComparison.Ordinal);
        Assert.Contains("SIMULATED", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_device_without_a_vehicle_gives_exit_code_2()
    {
        var (code, text) = await RunAsync(["--device", "mock:empty"]);

        Assert.Equal(2, code);
        Assert.Contains("Connection failed", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--bitrate 250")]
    [InlineData("--simulate --port COM3")]
    [InlineData("--simulate --bitrate 125")]
    [InlineData("--port COM3 --device mock:vehicle")]
    [InlineData("--devices --simulate")]
    public async Task Wrong_arguments_give_the_usage_and_exit_code_1(string line)
    {
        var (code, text) = await RunAsync(line.Split(' '));

        Assert.Equal(1, code);
        Assert.Contains("Usage:", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/dev/ttyS0")]
    [InlineData("/dev/rfcomm0")]
    public async Task A_port_that_is_not_usb_serial_is_never_opened(string port)
    {
        var (code, text) = await RunAsync(["--port", port]);

        Assert.Equal(1, code);
        Assert.Contains("is not a USB serial port name", text, StringComparison.Ordinal);
    }
}
