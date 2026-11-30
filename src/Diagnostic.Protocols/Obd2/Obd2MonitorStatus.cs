// The bit layout in this file is adapted from Wikipedia, "OBD-II PIDs"
// https://en.wikipedia.org/wiki/OBD-II_PIDs (CC BY-SA 4.0), consulted 2026-11-30.
// It is not verified against the SAE J1979 text or against real hardware. See ../SOURCES.md.
namespace Diagnostic.Protocols;

public enum Obd2IgnitionType
{
    Spark,
    Compression
}

/// <param name="IsComplete">Null when the monitor is not available: nothing is claimed about it.</param>
public sealed record Obd2Monitor(string Name, bool IsAvailable, bool? IsComplete);

/// <param name="IsMilOn">State of the malfunction indicator lamp (check engine light).</param>
/// <param name="ConfirmedDtcCount">Number of confirmed emissions-related trouble codes.</param>
public sealed record Obd2MonitorStatus(
    bool IsMilOn,
    int ConfirmedDtcCount,
    Obd2IgnitionType Ignition,
    IReadOnlyList<Obd2Monitor> Monitors);

public static class Obd2MonitorStatusParser
{
    public const byte Pid = 0x01;

    // The index is the bit number. Null marks a reserved bit.
    private static readonly string[] CommonMonitors = ["Misfire", "Fuel system", "Components"];

    private static readonly string?[] SparkMonitors =
    [
        "Catalyst",
        "Heated catalyst",
        "Evaporative system",
        "Secondary air system",
        "Gasoline particulate filter",
        "Oxygen sensor",
        "Oxygen sensor heater",
        "EGR and/or VVT system",
    ];

    private static readonly string?[] CompressionMonitors =
    [
        "NMHC catalyst",
        "NOx/SCR aftertreatment",
        null,
        "Boost pressure",
        null,
        "Exhaust gas sensor",
        "Particulate matter filter",
        "EGR and/or VVT system",
    ];

    public static ParseResult<Obd2MonitorStatus> Parse(byte[] response)
    {
        var failure = ServiceResponse.CheckPositive<Obd2MonitorStatus>(response, Obd2Service.CurrentData);
        if (failure is not null)
        {
            return failure;
        }

        if (response.Length != 6 || response[1] != Pid)
        {
            return ServiceResponse.Invalid<Obd2MonitorStatus>(
                $"Invalid monitor status response: {ServiceResponse.Hex(response)}");
        }

        var (a, b, c, d) = (response[2], response[3], response[4], response[5]);
        var ignition = (b & 0x08) != 0 ? Obd2IgnitionType.Compression : Obd2IgnitionType.Spark;

        var monitors = new List<Obd2Monitor>();
        for (var bit = 0; bit < CommonMonitors.Length; bit++)
        {
            // Byte B: bits 0 to 2 say "available", bits 4 to 6 say "incomplete".
            monitors.Add(Monitor(CommonMonitors[bit], (b & (1 << bit)) != 0, (b & (0x10 << bit)) != 0));
        }

        var specific = ignition == Obd2IgnitionType.Compression ? CompressionMonitors : SparkMonitors;
        for (var bit = 0; bit < specific.Length; bit++)
        {
            if (specific[bit] is { } name)
            {
                monitors.Add(Monitor(name, (c & (1 << bit)) != 0, (d & (1 << bit)) != 0));
            }
        }

        return ParseResult<Obd2MonitorStatus>.Ok(
            new Obd2MonitorStatus((a & 0x80) != 0, a & 0x7F, ignition, monitors));
    }

    private static Obd2Monitor Monitor(string name, bool isAvailable, bool isIncomplete) =>
        new(name, isAvailable, isAvailable ? !isIncomplete : null);
}
