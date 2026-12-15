using System.Globalization;
using System.IO.Ports;
using Adapters.Abstractions;
using Adapters.IsoTp;
using Adapters.Mock;
using Adapters.Slcan;
using Contracts;
using Diagnostic.Core;
using Diagnostic.Protocols;

namespace Diagnostic.Cli;

/// <summary>Read-only console scanner: every ECU is listed with its own codes and live data.</summary>
public static class CliRunner
{
    private const string Usage =
        "Usage: --ports | --simulate | --port <name> [--bitrate 500|250]   add --watch for repeated live data";

    private static readonly TimeSpan DetectWindow = TimeSpan.FromSeconds(1);

    /// <summary>Returns 0 on success, 1 for wrong arguments and 2 when the vehicle could not be read.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);

        if (args.Contains("--ports"))
        {
            foreach (var name in SerialPort.GetPortNames())
            {
                output.WriteLine(name);
            }

            return 0;
        }

        var simulate = args.Contains("--simulate");
        var port = ValueOf(args, "--port");
        var rate = ValueOf(args, "--bitrate") ?? "500";
        if (simulate == (port is not null) || rate is not ("500" or "250"))
        {
            output.WriteLine(Usage);
            return 1;
        }

        try
        {
            IVciAdapter adapter;
            string adapterId;
            if (port is null)
            {
                adapter = SimulatedCanAdapter.CreateObd2(SimulatedVehicles.Sedan);
                adapterId = $"{SimulatedVehicles.Sedan.AdapterId}-obd2-can";
                output.WriteLine("SIMULATED data, no vehicle is connected.");
            }
            else
            {
                var bitrate = rate == "500" ? SlcanBitrate.Kbps500 : SlcanBitrate.Kbps250;
                ICanChannel Open() => SlcanCanChannel.OpenSerial(port, bitrate);
                var first = await DetectAsync(Open, DetectWindow, ct);
                if (first is null)
                {
                    output.WriteLine("No ECU answered with 11-bit or 29-bit identifiers. Check ignition and bit rate.");
                    return 2;
                }

                adapterId = $"slcan-{port}";
                adapter = new IsoTpVciAdapter(
                    new AdapterInfo(adapterId, $"SLCAN on {port}", "SLCAN", "Serial", "unknown", []),
                    Open,
                    first.ToIsoTpOptions(),
                    false);
            }

            await using var manager = new VciConnectionManager(adapter);
            return await ScanAsync(
                new DiagnosticService(manager), adapterId, args.Contains("--watch"), output, ct);
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            output.WriteLine($"Adapter error: {ex.Message}");
            return 2;
        }
    }

    /// <summary>Finds the identifier size of the vehicle: 11 bit first, then 29 bit.</summary>
    public static async Task<Obd2CanEcuAddress?> DetectAsync(
        Func<ICanChannel> open, TimeSpan window, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(open);
        var channel = open();
        try
        {
            foreach (var extended in new[] { false, true })
            {
                var found = await new Obd2CanEcuDiscovery(channel, extendedIds: extended).DiscoverAsync(window, ct);
                ct.ThrowIfCancellationRequested();
                if (found.Value is { Count: > 0 } ecus)
                {
                    return ecus[0];
                }
            }

            return null;
        }
        finally
        {
            if (channel is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }
        }
    }

    private static async Task<int> ScanAsync(
        DiagnosticService service, string adapterId, bool watch, TextWriter output, CancellationToken ct)
    {
        var session = await service.StartSessionAsync(adapterId, null, ct);
        if (session.Data is null)
        {
            output.WriteLine($"Connection failed: {session.Status}. {session.Message}");
            return 2;
        }

        var id = session.Data.SessionId;
        var vin = await service.ReadVehicleIdentityAsync(id, ct);
        output.WriteLine($"VIN: {vin.Data?.Vin ?? $"not read ({vin.Status})"}");

        var found = await service.DiscoverEcusAsync(id, ct);
        var ecus = found.Data?.Where(e => e.IsReadable).Select(e => e.EcuId).ToList() ?? [];
        if (ecus.Count == 0)
        {
            output.WriteLine($"Discovery: {found.Status}. Using the generic ECU.");
            ecus.Add(DiagnosticService.Obd2EcuId);
        }

        var answered = new List<string>();
        foreach (var ecu in ecus)
        {
            output.WriteLine($"== ECU {ecu}");
            var dtcs = await service.ReadDtcsAsync(id, ecu, ct);
            if (dtcs.Data is null)
            {
                output.WriteLine($"  Trouble codes not read: {dtcs.Status}. {dtcs.Message}");
            }
            else
            {
                var note = dtcs.Status == OperationStatus.Success ? string.Empty : $" (incomplete: {dtcs.Message})";
                output.WriteLine($"  Trouble codes: {dtcs.Data.Count}{note}");
                foreach (var dtc in dtcs.Data)
                {
                    output.WriteLine(
                        $"    {dtc.Code}{(dtc.IsConfirmed ? " stored" : "")}{(dtc.IsPending ? " pending" : "")}");
                }
            }

            // A silent ECU is not asked again.
            if (dtcs.Status != OperationStatus.Timeout && await PrintLiveAsync(service, id, ecu, output, ct))
            {
                answered.Add(ecu);
            }
        }

        while (watch && answered.Count > 0 && !ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            foreach (var ecu in answered)
            {
                output.WriteLine($"== ECU {ecu}");
                if (!await PrintLiveAsync(service, id, ecu, output, ct))
                {
                    return 2;
                }
            }
        }

        await service.EndSessionAsync(id, CancellationToken.None);
        return 0;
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
