using Adapters.Slcan;
using Adapters.Vci;
using Adapters.Vci.J2534;
using Adapters.Vci.Simulated;
using Contracts;
using Diagnostic.Core;

namespace Diagnostic.Cli;

/// <summary>
/// The console commands around Clear DTC: <c>clear-dtc</c> (changes the vehicle; needs <c>--confirm</c> and an
/// audit file) and <c>audit-report</c> (reads that file). Kept apart from the read-only scan.
/// </summary>
public static class ClearDtcCommand
{
    public const string Name = "clear-dtc";
    public const string ReportName = "audit-report";

    private const string Usage =
        "Usage: clear-dtc (--simulate | --device <id> [--bitrate 500|250]) --audit <file> --confirm\n"
        + "       audit-report <file>\n"
        + "clear-dtc erases stored trouble codes and related data in the vehicle. It does not repair a fault.";

    private static readonly TimeSpan DetectWindow = TimeSpan.FromSeconds(1);

    public static bool Handles(string[] args) => args is [Name or ReportName, ..];

    /// <summary>Returns 0 on success, 1 for wrong or unconfirmed arguments and 2 when it could not be done.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);

        if (args is [ReportName, var file])
        {
            return Report(file, output);
        }

        if (args is not [Name, ..] || !TryParse(args, out var options))
        {
            output.WriteLine(Usage);
            return 1;
        }

        try
        {
            var log = new FileServiceAuditLog(options.AuditFile);
            var rate = options.Bitrate == "250" ? 250_000u : 500_000u;
            var slcan = options.Bitrate == "250" ? SlcanBitrate.Kbps250 : SlcanBitrate.Kbps500;
            IReadOnlyList<ICanChannelSourceProvider> providers = options.Device is null
                ? [new MockCanProvider()]
                : [.. DefaultCanProviders.Create(new J2534Options { BaudRate = rate }, slcan), new MockCanProvider()];

            await using var manager = new VciConnectionManager(new AutoCanVciAdapter(providers, DetectWindow));

            // Without confirmation no adapter is opened; the clearer refuses and records it.
            if (options.Confirmed)
            {
                var connected = await manager.ConnectAsync(options.Device ?? "mock:vehicle", ct);
                if (connected.Status != OperationStatus.Success)
                {
                    output.WriteLine($"Not connected: {connected.Status}. {connected.Message} Nothing was sent.");
                    return 2;
                }
            }

            return await ClearAsync(manager, log, options.Confirmed, output, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            output.WriteLine($"Error: {ex.Message}");
            return 2;
        }
    }

    /// <summary>Clears over an open connection and prints what was recorded.</summary>
    public static async Task<int> ClearAsync(
        VciConnectionManager manager, IServiceAuditLog log, bool confirmed, TextWriter output, CancellationToken ct)
    {
        var result = await new DtcClearer(manager, log).ClearAsync(confirmed, ct);
        if (result.IsSimulated)
        {
            output.WriteLine("SIMULATED: no real vehicle was changed.");
        }

        if (result.Status == OperationStatus.Success)
        {
            output.WriteLine("The ECU accepted the request. Read the codes again to see the result.");
        }
        else
        {
            var sent = confirmed && result.Status != OperationStatus.SafetyPreconditionFailed;
            output.WriteLine(sent ? $"Not confirmed by the ECU: {result.Status}. {result.Message}" : result.Message);
        }

        if (result.Status == OperationStatus.Success && result.Message is not null)
        {
            output.WriteLine(result.Message);
        }

        return result.Status == OperationStatus.Success ? 0 : confirmed ? 2 : 1;
    }

    private static int Report(string file, TextWriter output)
    {
        try
        {
            // A mistyped path must not look like a vehicle with no history.
            if (!File.Exists(file))
            {
                output.WriteLine($"No audit file at '{file}'.");
                return 2;
            }

            var content = new FileServiceAuditLog(file).Read();
            output.Write(ServiceAuditReport.Format(content.Entries, content.DamagedLines));
            return content.DamagedLines == 0 ? 0 : 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            output.WriteLine($"Error: {ex.Message}");
            return 2;
        }
    }

    private static bool TryParse(string[] args, out Options options)
    {
        options = new Options(string.Empty, null, null, false);
        bool simulate = false, confirmed = false;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 1; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--simulate" when !simulate:
                    simulate = true;
                    break;
                case "--confirm" when !confirmed:
                    confirmed = true;
                    break;
                case "--device" or "--audit" or "--bitrate"
                    when index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal):
                    if (!values.TryAdd(args[index], args[++index]))
                    {
                        return false;
                    }

                    break;
                default:
                    return false;
            }
        }

        var device = values.GetValueOrDefault("--device");
        var rate = values.GetValueOrDefault("--bitrate");
        if (!values.TryGetValue("--audit", out var audit)
            || simulate == (device is not null)
            || rate is not (null or "500" or "250")
            || (rate is not null && (simulate || device!.StartsWith("socketcan:", StringComparison.OrdinalIgnoreCase))))
        {
            return false;
        }

        options = new Options(audit, device, rate, confirmed);
        return true;
    }

    private sealed record Options(string AuditFile, string? Device, string? Bitrate, bool Confirmed);
}
