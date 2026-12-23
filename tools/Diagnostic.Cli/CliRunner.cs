using System.Globalization;
using Adapters.Slcan;
using Adapters.Vci;
using Adapters.Vci.J2534;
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
        "Usage: --devices | --simulate | --port <name> | --device <id> [--bitrate 500|250]\n"
        + "Optional reads per ECU: --pids --info --freeze --monitors --uds-dtcs --uds-count --uds-ping --did <4 hex digits>\n"
        + "--watch repeats live data";

    private static readonly string[] Flags =
    [
        "--devices", "--ports", "--simulate", "--watch", "--info", "--freeze", "--monitors", "--uds-dtcs",
        "--uds-count", "--uds-ping", "--pids",
    ];

    private static readonly string[] ValueOptions = ["--port", "--device", "--bitrate", "--did"];

    // UDS DTC status bits: pending (0x04) or confirmed (0x08).
    private const byte UdsStatusMask = 0x0C;

    private static readonly TimeSpan DetectWindow = TimeSpan.FromSeconds(1);

    /// <summary>Returns 0 on success, 1 for wrong arguments and 2 when the vehicle could not be read.</summary>
    public static Task<int> RunAsync(string[] args, TextWriter output, CancellationToken ct) =>
        RunAsync(args, output, null, ct);

    /// <summary>The same with the operating system access of the providers replaced (for tests).</summary>
    public static async Task<int> RunAsync(
        string[] args, TextWriter output, CanHardwareSeams? hardware, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);

        // Nothing is ignored silently: a misspelled --bitrate must not open the bus at the default rate.
        if (!TryParse(args, out var options))
        {
            output.WriteLine(Usage);
            return 1;
        }

        var listDevices = options.ContainsKey("--devices") || options.ContainsKey("--ports");
        var simulate = options.ContainsKey("--simulate");
        var port = options.GetValueOrDefault("--port");
        var device = options.GetValueOrDefault("--device");
        var rate = options.GetValueOrDefault("--bitrate") ?? "500";
        var selectors = (simulate ? 1 : 0) + (port is not null ? 1 : 0) + (device is not null ? 1 : 0);
        if (rate is not ("500" or "250")
            || (listDevices ? selectors != 0 : selectors != 1)
            || !TryReadOptions(options, out var reads))
        {
            output.WriteLine(Usage);
            return 1;
        }

        if (options.ContainsKey("--bitrate")
            && device?.StartsWith("socketcan:", StringComparison.OrdinalIgnoreCase) == true)
        {
            output.WriteLine("SocketCAN takes the bit rate from the system (ip link), so --bitrate cannot be used.");
            return 1;
        }

        // The bit rate is never probed: a wrong one can disturb the bus. SocketCAN takes it from the system.
        var bitrate = rate == "500" ? SlcanBitrate.Kbps500 : SlcanBitrate.Kbps250;
        var j2534 = new J2534Options { BaudRate = rate == "500" ? 500_000u : 250_000u };
        var mock = new MockCanProvider();
        IReadOnlyList<ICanChannelSourceProvider> providers;
        string adapterId;
        if (listDevices)
        {
            providers = [.. DefaultCanProviders.Create(j2534, bitrate, hardware), mock];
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
            providers = [new SlcanProvider(() => [portName], bitrate, hardware?.OpenSlcan)];
            adapterId = $"slcan:{portName}";
        }
        else
        {
            providers = [.. DefaultCanProviders.Create(j2534, bitrate, hardware), mock];
            adapterId = device ?? string.Empty;
        }

        try
        {
            if (listDevices)
            {
                return ListDevices(providers, output);
            }

            await using var manager = new VciConnectionManager(new AutoCanVciAdapter(providers, DetectWindow));
            return await ScanAsync(manager, adapterId, options.ContainsKey("--watch"), reads, output, ct);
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
    public static Task<int> ScanAsync(
        VciConnectionManager manager, string adapterId, bool watch, TextWriter output, CancellationToken ct) =>
        ScanAsync(manager, adapterId, watch, new CliReads(), output, ct);

    /// <summary>The same scan with the optional reads of <paramref name="reads"/>.</summary>
    public static async Task<int> ScanAsync(
        VciConnectionManager manager,
        string adapterId,
        bool watch,
        CliReads reads,
        TextWriter output,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reads);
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
            scanExitCode = await ScanConnectedAsync(
                service, manager, id, session.Data.IsSimulated, watch, reads, output, ct);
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
        CliReads reads,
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

            await PrintOptionalReadsAsync(service, manager, id, ecu.EcuId, reads, output, ct);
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

    private static bool TryParse(string[] args, out Dictionary<string, string?> options)
    {
        options = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            var name = args[index];
            string? value = null;
            if (ValueOptions.Contains(name))
            {
                if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    return false;
                }

                value = args[++index];
            }
            else if (!Flags.Contains(name))
            {
                return false;
            }

            if (!options.TryAdd(name, value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadOptions(Dictionary<string, string?> options, out CliReads reads)
    {
        ushort? identifier = null;
        if (options.TryGetValue("--did", out var text))
        {
            if (text is not { Length: 4 }
                || !ushort.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var parsed))
            {
                reads = new CliReads();
                return false;
            }

            identifier = parsed;
        }

        reads = new CliReads(
            options.ContainsKey("--info"),
            options.ContainsKey("--freeze"),
            options.ContainsKey("--monitors"),
            options.ContainsKey("--uds-dtcs"),
            identifier,
            options.ContainsKey("--pids"),
            options.ContainsKey("--uds-count"),
            options.ContainsKey("--uds-ping"));
        return true;
    }

    // A read that fails is printed with its status; it never stops the scan and never becomes a value.
    private static async Task PrintOptionalReadsAsync(
        DiagnosticService service,
        VciConnectionManager manager,
        Guid session,
        string ecu,
        CliReads reads,
        TextWriter output,
        CancellationToken ct)
    {
        if (reads.Parameters)
        {
            var parameters = await service.GetSupportedParametersAsync(session, ecu, ct);
            if (parameters.Data is null)
            {
                output.WriteLine($"  Supported parameters not read: {parameters.Status}. {parameters.Message}");
            }
            else
            {
                output.WriteLine($"  Supported parameters: {parameters.Data.Count}");
                foreach (var parameter in parameters.Data)
                {
                    output.WriteLine($"    {parameter.ParameterId} {parameter.Name} ({parameter.Unit})");
                }
            }
        }

        if (reads.Info)
        {
            var info = await service.ReadEcuInfoAsync(session, ecu, ct);
            if (info.Data is null)
            {
                output.WriteLine($"  ECU information not read: {info.Status}. {info.Message}");
            }
            else
            {
                foreach (var entry in info.Data.Entries)
                {
                    output.WriteLine($"  {entry.Field}: {entry.Value ?? $"not read ({entry.Status})"}");
                }
            }
        }

        if (reads.FreezeFrame)
        {
            var frame = await service.ReadFreezeFrameAsync(session, ecu, null, ct);
            if (frame.Data is null)
            {
                output.WriteLine(frame.Status == OperationStatus.Success
                    ? "  Freeze frame: none stored"
                    : $"  Freeze frame not read: {frame.Status}. {frame.Message}");
            }
            else
            {
                var partial = frame.Status == OperationStatus.Success ? string.Empty : " (incomplete)";
                output.WriteLine($"  Freeze frame for {frame.Data.DtcCode}{partial}:");
                foreach (var point in frame.Data.Values)
                {
                    var value = point.Value.ToString("0.##", CultureInfo.InvariantCulture);
                    output.WriteLine($"    {point.Name}: {value} {point.Unit}");
                }
            }
        }

        if (reads.Monitors)
        {
            var monitors = await new MonitorStatusReader(manager).ReadAsync(ecu, ct);
            if (monitors.Data is null)
            {
                output.WriteLine($"  Monitor status not read: {monitors.Status}. {monitors.Message}");
            }
            else
            {
                output.WriteLine($"  Check engine light: {(monitors.Data.IsMilOn ? "on" : "off")}");
                foreach (var monitor in monitors.Data.Monitors.Where(m => m.IsAvailable))
                {
                    var state = monitor.IsComplete == true ? "complete" : "not complete";
                    output.WriteLine($"    {monitor.Name}: {state}");
                }
            }
        }

        if (!reads.UdsDtcs && !reads.UdsCount && !reads.UdsPing && reads.Identifier is null)
        {
            return;
        }

        // Not verified on real hardware that ECUs answer UDS on these identifiers (see UdsEcuReader).
        var uds = new UdsEcuReader(manager);
        if (reads.UdsDtcs)
        {
            var dtcs = await uds.ReadDtcsByStatusMaskAsync(ecu, UdsStatusMask, ct);
            if (dtcs.Data is null)
            {
                output.WriteLine($"  UDS trouble codes not read: {dtcs.Status}. {dtcs.Message}");
            }
            else
            {
                output.WriteLine($"  UDS trouble codes: {dtcs.Data.Count}");
                foreach (var dtc in dtcs.Data)
                {
                    output.WriteLine($"    {dtc.Code} status {dtc.StatusByte:X2}");
                }
            }
        }

        if (reads.UdsCount)
        {
            var count = await uds.CountDtcsByStatusMaskAsync(ecu, UdsStatusMask, ct);
            output.WriteLine(count.Data is null
                ? $"  UDS trouble code count not read: {count.Status}. {count.Message}"
                : $"  UDS trouble code count: {count.Data.Count}");
        }

        if (reads.UdsPing)
        {
            var ping = await uds.TesterPresentAsync(ecu, ct);
            output.WriteLine(ping.Status == OperationStatus.Success
                ? "  UDS TesterPresent: answered"
                : $"  UDS TesterPresent: no positive answer: {ping.Status}. {ping.Message}");
        }

        if (reads.Identifier is { } identifier)
        {
            var data = await uds.ReadDataByIdentifierAsync(ecu, identifier, ct);
            output.WriteLine(data.Data is null
                ? $"  DID {identifier:X4} not read: {data.Status}. {data.Message}"
                : $"  DID {identifier:X4} (hex): {Convert.ToHexString(data.Data)}");
        }
    }
}
