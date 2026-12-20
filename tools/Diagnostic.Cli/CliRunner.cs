using System.Globalization;
using Adapters.Slcan;
using Adapters.Vci;
using Adapters.Vci.Simulated;
using Contracts;
using Diagnostic.Core;

namespace Diagnostic.Cli;

/// <summary>
/// Read-only console scanner: every ECU is listed with its own trouble codes and live data. It goes through the
/// same stack as the desktop app (providers, AutoCanVciAdapter, VciConnectionManager, DiagnosticService), so
/// SocketCAN, J2534, SLCAN and the SIMULATED Mock VCI devices all work here. It never writes to the vehicle.
/// Permanent trouble codes (service 0A) are NOT shown: the layout of the 4A answer is not verified.
/// </summary>
public static class CliRunner
{
    private const string Usage =
        "Usage: --devices | --simulate | --port <name> [--bitrate 500|250] | --device <id>   add --watch for repeated live data";

    private static readonly TimeSpan DetectWindow = TimeSpan.FromSeconds(1);

    /// <summary>Returns 0 on success, 1 for wrong arguments and 2 when the vehicle could not be read.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);

        var listDevices = args.Contains("--devices") || args.Contains("--ports");
        var simulate = args.Contains("--simulate");
        var port = ValueOf(args, "--port");
        var device = ValueOf(args, "--device");
        var rate = ValueOf(args, "--bitrate") ?? "500";
        var selectors = (simulate ? 1 : 0) + (port is not null ? 1 : 0) + (device is not null ? 1 : 0);
        if (rate is not ("500" or "250") || (listDevices ? selectors != 0 : selectors != 1))
        {
            output.WriteLine(Usage);
            return 1;
        }

        var mock = new MockCanProvider();
        IReadOnlyList<ICanChannelSourceProvider> providers;
        string adapterId;
        if (listDevices)
        {
            providers = [.. DefaultCanProviders.Create(), mock];
            adapterId = string.Empty;
        }
        else if (simulate)
        {
            providers = [mock];
            adapterId = "mock:vehicle";
        }
        else if (port is not null)
        {
            if (!SlcanPortFilter.IsCandidate(port))
            {
                output.WriteLine(
                    $"'{port}' is not a USB serial port name (COM<n>, ttyUSB<n>, ttyACM<n>, cu.usbmodem*, cu.usbserial*), so it is not opened.");
                return 1;
            }

            string portName = port;
            var bitrate = rate == "500" ? SlcanBitrate.Kbps500 : SlcanBitrate.Kbps250;
            providers = [new SlcanProvider(() => [portName], bitrate)];
            adapterId = $"slcan:{portName}";
        }
        else
        {
            providers = [.. DefaultCanProviders.Create(), mock];
            adapterId = device ?? string.Empty;
        }

        try
        {
            if (listDevices)
            {
                return ListDevices(providers, output);
            }

            await using var manager = new VciConnectionManager(new AutoCanVciAdapter(providers, DetectWindow));
            return await ScanAsync(manager, adapterId, args.Contains("--watch"), output, ct);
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

    /// <summary>
    /// Scans over an existing connection manager. The diagnostic session it starts is always ended, whether the
    /// scan succeeds, fails, stops early or is cancelled (cancellation reaches the caller as an exception).
    /// Returns 0 on success and 2 when the vehicle could not be read.
    /// </summary>
    public static async Task<int> ScanAsync(
        VciConnectionManager manager, string adapterId, bool watch, TextWriter output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(output);

        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync(adapterId, null, ct);
        if (session.Data is null)
        {
            output.WriteLine($"Connection failed: {session.Status}. {session.Message}");
            return 2;
        }

        var id = session.Data.SessionId;
        int scanExitCode;
        OperationResult<bool> closeResult;
        try
        {
            scanExitCode = await ScanConnectedAsync(service, manager, id, session.Data.IsSimulated, watch, output, ct);
        }
        finally
        {
            closeResult = await service.EndSessionAsync(id, CancellationToken.None);
        }

        if (closeResult.Status != OperationStatus.Success)
        {
            output.WriteLine($"Session close failed: {closeResult.Status}. {closeResult.ErrorCode}. {closeResult.Message}");
            return 2;
        }

        return scanExitCode;
    }

    private static async Task<int> ScanConnectedAsync(
        DiagnosticService service,
        VciConnectionManager manager,
        Guid id,
        bool simulated,
        bool watch,
        TextWriter output,
        CancellationToken ct)
    {
        if (simulated)
        {
            output.WriteLine("SIMULATED data, no vehicle is connected.");
        }

        var vin = await service.ReadVehicleIdentityAsync(id, ct);
        output.WriteLine($"VIN: {vin.Data?.Vin ?? $"not read ({vin.Status})"}");

        var scan = await service.FullScanAsync(id, ct);
        if (scan.Data is null || scan.Data.Count == 0)
        {
            output.WriteLine($"No ECU answered: {scan.Status}. {scan.Message}");
            return 2;
        }

        var vinReader = new EcuVinReader(manager);
        var answered = new List<string>();
        foreach (var ecu in scan.Data)
        {
            output.WriteLine($"== ECU {ecu.EcuId} ({ecu.Status})");
            if (ecu.Status != EcuScanStatus.Responded)
            {
                continue;
            }

            output.WriteLine($"  Trouble codes: {ecu.Dtcs.Count()}");
            foreach (var dtc in ecu.Dtcs)
            {
                output.WriteLine(
                    $"    {dtc.Code}{(dtc.IsConfirmed ? " stored" : string.Empty)}{(dtc.IsPending ? " pending" : string.Empty)}");
            }

            await PrintEcuVinAsync(vinReader, ecu.EcuId, output, ct);
            if (await PrintLiveAsync(service, id, ecu.EcuId, output, ct))
            {
                answered.Add(ecu.EcuId);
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

        return 0;
    }

    private static int ListDevices(IReadOnlyList<ICanChannelSourceProvider> providers, TextWriter output)
    {
        var count = 0;
        foreach (var source in providers.SelectMany(p => p.Enumerate()))
        {
            output.WriteLine($"{source.Id}\t{source.DisplayName}");
            count++;
        }

        if (count == 0)
        {
            output.WriteLine("No devices found.");
        }

        return 0;
    }

    private static async Task PrintEcuVinAsync(
        EcuVinReader reader, string ecu, TextWriter output, CancellationToken ct)
    {
        // Not every ECU holds the VIN, so a missing one is not reported as a problem.
        var vin = await reader.ReadAsync(ecu, ct);
        if (vin.Status == OperationStatus.Success && vin.Data is not null)
        {
            output.WriteLine($"  VIN of this ECU: {vin.Data}");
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
