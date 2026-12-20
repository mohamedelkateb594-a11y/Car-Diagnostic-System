using System.Globalization;
using Adapters.Abstractions;
using Adapters.Slcan;
using Adapters.Vci;
using Adapters.Vci.Simulated;
using Contracts;
using Diagnostic.Core;

namespace Diagnostic.Cli;

/// <summary>
/// Read-only console scanner over the same VCI layer as the desktop app (SocketCAN, J2534, SLCAN, Mock VCI).
/// It reads the VIN, finds the ECUs and prints each ECU's trouble codes and live data separately. It never clears
/// codes and never writes. Not tested with a real adapter or vehicle.
/// </summary>
public static class CliRunner
{
    private const string Usage =
        "Usage: --list | --device <id> | --mock   [--bitrate 500|250 (SLCAN)] [--watch]\n" +
        "Read-only: nothing is cleared or written. --mock uses the SIMULATED device mock:vehicle.";

    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>0 = done, 1 = wrong arguments, 2 = the vehicle could not be read.</summary>
    public static Task<int> RunAsync(string[] args, TextWriter output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        var rate = ValueOf(args, "--bitrate") ?? "500";
        if (rate is not ("500" or "250"))
        {
            ArgumentNullException.ThrowIfNull(output);
            output.WriteLine(Usage);
            return Task.FromResult(1);
        }

        var bitrate = rate == "500" ? SlcanBitrate.Kbps500 : SlcanBitrate.Kbps250;
        var providers = DefaultCanProviders.Create()
            .Where(p => p.Name != "SLCAN")
            .Append(new SlcanProvider(bitrate: bitrate))
            .Append(new MockCanProvider())
            .ToArray();
        return RunAsync(args, output, providers, ct);
    }

    /// <param name="options">Timeouts of the diagnostic core; null = the defaults. Tests make them short.</param>
    /// <param name="detectWindow">How long to listen when finding the identifier size; null = the default.</param>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        IReadOnlyList<ICanChannelSourceProvider> providers,
        CancellationToken ct,
        DiagnosticOptions? options = null,
        TimeSpan? detectWindow = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(providers);

        var list = args.Contains("--list");
        var device = args.Contains("--mock") ? "mock:vehicle" : ValueOf(args, "--device");
        if (list == (device is not null))
        {
            output.WriteLine(Usage);
            return 1;
        }

        try
        {
            await using var manager = new VciConnectionManager(
                new AutoCanVciAdapter(providers, detectWindow), options);
            return list
                ? await ListAsync(manager, output, ct)
                : await ScanAsync(new DiagnosticService(manager), device!, args.Contains("--watch"), output, ct);
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
    }

    private static async Task<int> ListAsync(VciConnectionManager manager, TextWriter output, CancellationToken ct)
    {
        var found = await manager.DiscoverAsync(ct);
        if (found.Data is null)
        {
            output.WriteLine($"Discovery failed: {found.Status}. {found.Message}");
            return 2;
        }

        if (found.Data.Count == 0)
        {
            output.WriteLine("No device found.");
        }

        foreach (var adapter in found.Data)
        {
            output.WriteLine($"{adapter.AdapterId}   {adapter.DisplayName}");
        }

        return 0;
    }

    private static async Task<int> ScanAsync(
        DiagnosticService service, string device, bool watch, TextWriter output, CancellationToken ct)
    {
        var session = await service.StartSessionAsync(device, null, ct);
        if (session.Data is null)
        {
            output.WriteLine($"Connection failed: {session.Status} {session.ErrorCode}. {session.Message}");
            return 2;
        }

        if (session.Data.IsSimulated)
        {
            output.WriteLine("SIMULATED data: no vehicle is connected.");
        }

        var id = session.Data.SessionId;
        try
        {
            var vin = await service.ReadVehicleIdentityAsync(id, ct);
            output.WriteLine($"VIN: {vin.Data?.Vin ?? $"not read ({vin.Status})"}");

            var found = await service.DiscoverEcusAsync(id, ct);
            var ecus = found.Data?.Where(e => e.IsReadable).Select(e => e.EcuId).ToList() ?? [];
            if (ecus.Count == 0)
            {
                output.WriteLine($"ECU discovery: {found.Status}. Using the generic ECU.");
                ecus.Add(DiagnosticService.Obd2EcuId);
            }

            var answered = new List<string>();
            foreach (var ecu in ecus)
            {
                output.WriteLine($"== ECU {ecu}");
                var dtcs = await service.ReadDtcsAsync(id, ecu, ct);
                PrintDtcs(dtcs, output);

                // A silent ECU is not asked for live data as well.
                if (dtcs.Status != OperationStatus.Timeout && await PrintLiveAsync(service, id, ecu, output, ct))
                {
                    answered.Add(ecu);
                }
            }

            while (watch && answered.Count > 0)
            {
                await Task.Delay(WatchInterval, ct);
                foreach (var ecu in answered)
                {
                    output.WriteLine($"== ECU {ecu}");
                    if (!await PrintLiveAsync(service, id, ecu, output, ct))
                    {
                        output.WriteLine("Connection lost. Stopping.");
                        return 2;
                    }
                }
            }

            return 0;
        }
        finally
        {
            await service.EndSessionAsync(id, CancellationToken.None);
        }
    }

    private static void PrintDtcs(OperationResult<IReadOnlyList<DtcRecord>> dtcs, TextWriter output)
    {
        if (dtcs.Data is null)
        {
            output.WriteLine(dtcs.Status == OperationStatus.Timeout
                ? "  The ECU did not answer."
                : $"  Trouble codes not read: {dtcs.Status}. {dtcs.Message}");
            return;
        }

        var note = dtcs.Status == OperationStatus.Success ? string.Empty : $" (incomplete: {dtcs.Message})";
        output.WriteLine($"  Trouble codes: {dtcs.Data.Count}{note}");
        foreach (var dtc in dtcs.Data)
        {
            output.WriteLine($"    {dtc.Code}{(dtc.IsConfirmed ? " stored" : string.Empty)}{(dtc.IsPending ? " pending" : string.Empty)}");
        }
    }

    private static async Task<bool> PrintLiveAsync(
        DiagnosticService service, Guid session, string ecu, TextWriter output, CancellationToken ct)
    {
        var live = await service.ReadLiveDataAsync(session, ecu, [], ct);
        if (live.Data is null || live.Data.Count == 0)
        {
            output.WriteLine($"  No live data: {live.Status}. {live.Message}");
            return false;
        }

        foreach (var point in live.Data)
        {
            var value = point.Value.ToString("0.##", CultureInfo.InvariantCulture);
            output.WriteLine($"  {point.Name}: {value} {point.Unit}");
        }

        return true;
    }

    private static string? ValueOf(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
