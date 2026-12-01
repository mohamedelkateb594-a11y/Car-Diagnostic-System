using Contracts;

namespace Diagnostic.Protocols.Tests;

/// <summary>TEST DATA: all response bytes are synthetic.</summary>
public class Obd2MonitorStatusTests
{
    private static byte[] Bytes(string hex) => Convert.FromHexString(hex);

    private static Obd2MonitorStatus Parse(string hex)
    {
        var result = Obd2MonitorStatusParser.Parse(Bytes(hex));
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.NotNull(result.Value);
        return result.Value;
    }

    private static string Names(Obd2MonitorStatus status) =>
        string.Join(',', status.Monitors.Select(m => m.Name));

    [Theory]
    [InlineData("410100000000", false, 0)]
    [InlineData("410183000000", true, 3)]
    [InlineData("4101FF000000", true, 127)]
    public void First_byte_holds_light_state_and_code_count(string response, bool milOn, int count)
    {
        var status = Parse(response);

        Assert.Equal(milOn, status.IsMilOn);
        Assert.Equal(count, status.ConfirmedDtcCount);
    }

    [Fact]
    public void Spark_ignition_lists_its_monitors()
    {
        var status = Parse("41010007FF00");

        Assert.Equal(Obd2IgnitionType.Spark, status.Ignition);
        Assert.Equal(
            "Misfire,Fuel system,Components,Catalyst,Heated catalyst,Evaporative system,Secondary air system,"
            + "Gasoline particulate filter,Oxygen sensor,Oxygen sensor heater,EGR and/or VVT system",
            Names(status));
        Assert.All(status.Monitors, m => Assert.True(m.IsAvailable));
        Assert.All(status.Monitors, m => Assert.True(m.IsComplete));
    }

    [Fact]
    public void Compression_ignition_skips_reserved_bits()
    {
        var status = Parse("4101000FFF00");

        Assert.Equal(Obd2IgnitionType.Compression, status.Ignition);
        Assert.Equal(
            "Misfire,Fuel system,Components,NMHC catalyst,NOx/SCR aftertreatment,Boost pressure,"
            + "Exhaust gas sensor,Particulate matter filter,EGR and/or VVT system",
            Names(status));
    }

    [Fact]
    public void Completeness_is_reported_only_for_available_monitors()
    {
        // Misfire and fuel system available, fuel system incomplete. Catalyst and evaporative
        // available; evaporative and the unavailable heated catalyst have the incomplete bit set.
        var status = Parse("410100230506");

        var available = status.Monitors
            .Where(m => m.IsAvailable)
            .Select(m => $"{m.Name}={m.IsComplete}");
        Assert.Equal(
            "Misfire=True|Fuel system=False|Catalyst=True|Evaporative system=False",
            string.Join('|', available));
        Assert.All(status.Monitors.Where(m => !m.IsAvailable), m => Assert.Null(m.IsComplete));
    }

    [Theory]
    [InlineData("")]
    [InlineData("4101000000")]
    [InlineData("41010000000000")]
    [InlineData("410200000000")]
    [InlineData("420100000000")]
    public void Malformed_response_is_invalid(string response)
    {
        var result = Obd2MonitorStatusParser.Parse(Bytes(response));

        Assert.Equal(OperationStatus.InvalidResponse, result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Negative_response_is_not_a_success()
    {
        var result = Obd2MonitorStatusParser.Parse(Bytes("7F0112"));

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("NegativeResponse", result.ErrorCode);
        Assert.Null(result.Value);
    }
}
