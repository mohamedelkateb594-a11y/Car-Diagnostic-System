using Adapters.Abstractions;
using Contracts;

namespace Diagnostic.Core;

/// <summary>
/// Records what happens on an <see cref="IVciAdapter"/> in a <see cref="ConnectionLog"/>: discovery, connect, disconnect,
/// and failed requests. The same failure repeated by the next request is logged once, so that a silent ECU polled
/// for live data does not fill the log. Pass it to <see cref="VciConnectionManager"/> instead of the adapter.
/// </summary>
public sealed class LoggingVciAdapter(IVciAdapter inner, ConnectionLog log) : IVciAdapter, IEcuAddressingAdapter
{
    private const int MaxLoggedRequestBytes = 16;
    private string? _lastFailure;

    public bool IsConnected => inner.IsConnected;

    public async Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct)
    {
        try
        {
            var found = await inner.DiscoverAsync(ct).ConfigureAwait(false);
            log.Add(ConnectionLogLevel.Info, "Discover", $"{found.Count} device(s) found.");
            return found;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Add(ConnectionLogLevel.Error, "DiscoverFailed", $"{ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public async Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct)
    {
        log.Add(ConnectionLogLevel.Info, "Connecting", $"Connecting to '{adapterId}'.");
        var result = await inner.ConnectAsync(adapterId, ct).ConfigureAwait(false);
        _lastFailure = null;
        if (result.Status == OperationStatus.Success)
        {
            log.Add(ConnectionLogLevel.Info, "Connected", $"Connected to '{adapterId}'.");
        }
        else
        {
            log.Add(ConnectionLogLevel.Error, "ConnectFailed", Describe(adapterId, result));
        }

        return result;
    }

    public async Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct)
    {
        var result = await inner.DisconnectAsync(ct).ConfigureAwait(false);
        _lastFailure = null;
        log.Add(
            result.Status == OperationStatus.Success ? ConnectionLogLevel.Info : ConnectionLogLevel.Warning,
            "Disconnected",
            result.Status == OperationStatus.Success ? "Disconnected." : Describe("adapter", result));
        return result;
    }

    public async Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct) =>
        Record("adapter", request, await inner.SendAsync(request, timeout, ct).ConfigureAwait(false));

    public bool CanAddress(string ecuId) => inner is IEcuAddressingAdapter addressing && addressing.CanAddress(ecuId);

    public async Task<OperationResult<byte[]>> SendToEcuAsync(
        string ecuId, byte[] request, TimeSpan timeout, CancellationToken ct)
    {
        if (inner is not IEcuAddressingAdapter addressing)
        {
            return Unsupported<byte[]>("UnknownEcu", "The adapter cannot address single ECUs.");
        }

        return Record(ecuId, request, await addressing.SendToEcuAsync(ecuId, request, timeout, ct).ConfigureAwait(false));
    }

    public async Task<OperationResult<IReadOnlyList<DiscoveredEcu>>> DiscoverEcusAsync(
        TimeSpan listenWindow, CancellationToken ct)
    {
        if (inner is not IEcuDiscoveryAdapter discovery)
        {
            return Unsupported<IReadOnlyList<DiscoveredEcu>>(
                "DiscoveryNotSupported", "The connected adapter cannot discover ECUs.");
        }

        var result = await discovery.DiscoverEcusAsync(listenWindow, ct).ConfigureAwait(false);
        log.Add(
            result.Status is OperationStatus.Success or OperationStatus.PartialSuccess
                ? ConnectionLogLevel.Info
                : ConnectionLogLevel.Warning,
            "DiscoverEcus",
            $"{result.Status}: {result.Data?.Count ?? 0} ECU(s).");
        return result;
    }

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    private static string Describe<T>(string target, OperationResult<T> result) =>
        $"{target}: {result.Status} {result.ErrorCode}. {result.Message}";

    private static OperationResult<T> Unsupported<T>(string code, string message) =>
        new(OperationStatus.Unsupported, default, message, code, DateTimeOffset.UtcNow, false);

    private OperationResult<byte[]> Record(string target, byte[] request, OperationResult<byte[]> result)
    {
        if (result.Status == OperationStatus.Success)
        {
            _lastFailure = null;
            return result;
        }

        var failure = $"{target}|{result.Status}|{result.ErrorCode}";
        if (failure != _lastFailure)
        {
            _lastFailure = failure;
            var shown = Convert.ToHexString(request.AsSpan(0, Math.Min(request.Length, MaxLoggedRequestBytes)));
            log.Add(
                ConnectionLogLevel.Warning,
                "RequestFailed",
                $"{target}: request {shown} gave {result.Status} {result.ErrorCode}. {result.Message}");
        }

        return result;
    }
}
