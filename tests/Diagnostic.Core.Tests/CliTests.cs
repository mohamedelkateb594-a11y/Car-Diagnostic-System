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
    public async Task Simulate_does_not_show_permanent_codes_because_their_layout_is_unverified()
    {
        var (code, text) = await RunAsync(["--simulate"]);

        Assert.Equal(0, code);
        Assert.DoesNotContain("ermanent", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Optional_reads_are_printed_per_ecu()
    {
        var (code, text) = await RunAsync(
            ["--simulate", "--info", "--freeze", "--monitors", "--uds-dtcs", "--did", "F187"]);

        Assert.Equal(0, code);
        Assert.Contains("PartNumber: SIM-PART-001", text, StringComparison.Ordinal);
        Assert.Contains("Freeze frame for P0133:", text, StringComparison.Ordinal);
        Assert.Contains("Check engine light: on", text, StringComparison.Ordinal);
        Assert.Contains("P0133-00 status 08", text, StringComparison.Ordinal);
        Assert.Contains("DID F187 (hex): 53494D2D504152542D303031", text, StringComparison.Ordinal);

        // The second ECU rejects UDS: that is reported, never shown as an empty list.
        Assert.Contains("UDS trouble codes not read:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("UDS trouble codes: 0", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Supported_parameters_uds_count_and_tester_present_are_read_per_ecu()
    {
        var (code, text) = await RunAsync(["--simulate", "--pids", "--uds-count", "--uds-ping"]);

        Assert.Equal(0, code);
        Assert.Contains("Supported parameters: 4", text, StringComparison.Ordinal);
        Assert.Contains("obd2.01.0C Engine speed (rpm)", text, StringComparison.Ordinal);
        Assert.Contains("UDS trouble code count: 1", text, StringComparison.Ordinal);
        Assert.Contains("UDS TesterPresent: answered", text, StringComparison.Ordinal);

        // The second ECU rejects both UDS services: reported, never shown as zero or as an answer.
        Assert.Contains("UDS trouble code count not read:", text, StringComparison.Ordinal);
        Assert.Contains("UDS TesterPresent: no positive answer:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("UDS trouble code count: 0", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--simulate --did")]
    [InlineData("--simulate --did F1")]
    [InlineData("--simulate --did ZZZZ")]
    public async Task A_bad_identifier_gives_the_usage(string line)
    {
        var (code, text) = await RunAsync(line.Split(' '));

        Assert.Equal(1, code);
        Assert.Contains("Usage:", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bit_rate_is_accepted_with_a_device_id()
    {
        var (code, text) = await RunAsync(["--device", "mock:vehicle", "--bitrate", "250"]);

        Assert.Equal(0, code);
        Assert.Contains("VIN: TESTVEH0123456789", text, StringComparison.Ordinal);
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
