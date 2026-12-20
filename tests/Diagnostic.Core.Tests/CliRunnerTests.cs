using Adapters.Vci.Simulated;
using Diagnostic.Cli;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: the console scanner against the SIMULATED Mock VCI devices.</summary>
public class CliRunnerTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(150);

    private static readonly DiagnosticOptions Options = new()
    {
        EcuDiscoveryWindow = Window,
        RequestTimeout = TimeSpan.FromMilliseconds(300),
    };

    private static async Task<(int Exit, string Text)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var exit = await CliRunner.RunAsync(args, output, [new MockCanProvider()], None, Options, Window);
        return (exit, output.ToString());
    }

    [Fact]
    public async Task List_prints_the_mock_devices()
    {
        var (exit, text) = await RunAsync("--list");

        Assert.Equal(0, exit);
        Assert.Contains("mock:vehicle", text, StringComparison.Ordinal);
        Assert.Contains("SIMULATED", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_mock_vehicle_is_read_ecu_by_ecu_and_a_silent_one_does_not_stop_it()
    {
        var (exit, text) = await RunAsync("--mock");

        Assert.Equal(0, exit);
        Assert.Contains("SIMULATED data", text, StringComparison.Ordinal);
        Assert.Contains("VIN: TESTVEH0123456789", text, StringComparison.Ordinal);
        Assert.Contains("== ECU can:7E8", text, StringComparison.Ordinal);
        Assert.Contains("P0133 stored", text, StringComparison.Ordinal);
        Assert.Contains("== ECU can:7E9", text, StringComparison.Ordinal);
        Assert.Contains("P0700 stored", text, StringComparison.Ordinal);
        Assert.Contains("== ECU can:7EA", text, StringComparison.Ordinal);
        Assert.Contains("The ECU did not answer.", text, StringComparison.Ordinal);
        Assert.Contains("rpm", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_device_is_a_connection_failure()
    {
        var (exit, text) = await RunAsync("--device", "nothing:1");

        Assert.Equal(2, exit);
        Assert.Contains("Connection failed", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_device_without_a_vehicle_says_no_ecu_answered()
    {
        var (exit, text) = await RunAsync("--device", "mock:empty");

        Assert.Equal(2, exit);
        Assert.Contains("NoEcuResponse", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("--list --mock")]
    [InlineData("--device")]
    public async Task Wrong_arguments_print_the_usage(string commandLine)
    {
        var (exit, text) = await RunAsync(commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(1, exit);
        Assert.Contains("Usage:", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unsupported_bit_rate_is_refused_before_anything_is_opened()
    {
        var output = new StringWriter();

        var exit = await CliRunner.RunAsync(["--mock", "--bitrate", "300"], output, None);

        Assert.Equal(1, exit);
        Assert.Contains("Usage:", output.ToString(), StringComparison.Ordinal);
    }
}
