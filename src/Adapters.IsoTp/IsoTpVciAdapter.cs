using Adapters.Abstractions;
using Contracts;
using Diagnostic.Protocols;

namespace Adapters.IsoTp;

/// <summary>
/// <see cref="IVciAdapter"/> over a frame-level <see cref="ICanChannel"/> using ISO-TP.
/// It reports transport outcomes only; the protocol layer interprets ECU replies.
/// It also discovers OBD-II ECUs and talks to one of them (<see cref="IEcuAddressingAdapter"/>).
/// </summary>
public sealed class IsoTpVciAdapter : IVciAdapter, IEcuAddressingAdapter
{
    private readonly AdapterInfo _info;
    private readonly Func<ICanChannel> _openChannel;
    private readonly IsoTpOptions _options;
    private readonly bool _simulated;
    private readonly TimeProvider _time;
    private ICanChannel? _channel;
    private IsoTpTransport? _transport;
    private bool _disposed;

    /// <param name="openChannel">Opens the channel on connect. A disposable channel is disposed on disconnect.</param>
    public IsoTpVciAdapter(
        AdapterInfo info,
        Func<ICanChannel> openChannel,
        IsoTpOptions options,
        bool isSimulated,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(openChannel);
        ArgumentNullException.ThrowIfNull(options);
        _info = info;
        _openChannel = openChannel;
        _options = options;
        _simulated = isSimulated;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// False after the channel was retired because it did not end a cancelled read (see
    /// <see cref="CanChannelHealth"/>). Connect again to open a new channel.
    /// </summary>
    public bool IsConnected =>
        _transport is not null && _channel is { } channel && !CanChannelHealth.IsRetired(channel);

    public Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<IReadOnlyList<AdapterInfo>>(ct);
        }

        IReadOnlyList<AdapterInfo> adapters = _disposed ? [] : [_info];
        return Task.FromResult(adapters);
    }

    public async Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return Result(OperationStatus.Cancelled, false, "Connection cancelled.", "Cancelled");
        }

        if (_disposed || adapterId != _info.AdapterId)
        {
            return Result(OperationStatus.Failed, false, "Unknown adapter.", "AdapterNotFound");
        }

        if (_transport is not null && !IsConnected)
        {
            // The channel was retired: it may still hold an unfinished read, so it is released and replaced.
            await CloseAsync().ConfigureAwait(false);
        }

        if (_transport is not null)
        {
            return Result(OperationStatus.Failed, false, "The adapter is already connected.", "AdapterBusy");
        }

        ICanChannel? channel = null;
        try
        {
            channel = _openChannel();
            if (CanChannelHealth.IsRetired(channel))
            {
                await ReleaseAsync(channel).ConfigureAwait(false);
                return Result(
                    OperationStatus.TransportError,
                    false,
                    "The channel still has an unfinished read; open a new channel.",
                    "CanChannelRetired");
            }

            _transport = new IsoTpTransport(channel, _options, _time);
            _channel = channel;
            return Result(OperationStatus.Success, true, null, null);
        }
        catch (Exception ex)
        {
            await ReleaseAsync(channel).ConfigureAwait(false);
            return Result(
                OperationStatus.TransportError, false, $"{ex.GetType().Name}: {ex.Message}", "ChannelOpenFailed");
        }
    }

    public async Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return Result(OperationStatus.Cancelled, false, "Disconnection cancelled.", "Cancelled");
        }

        try
        {
            await CloseAsync().ConfigureAwait(false);
            return Result(OperationStatus.Success, true, null, null);
        }
        catch (Exception ex)
        {
            return Result(
                OperationStatus.TransportError, false, $"{ex.GetType().Name}: {ex.Message}", "ChannelCloseFailed");
        }
    }

    public async Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct)
    {
        var transport = _transport;
        if (transport is null)
        {
            return Result<byte[]>(OperationStatus.NotConnected, null, "No channel is open.", "NotConnected");
        }

        return await ExchangeAsync(transport, request, timeout, ct).ConfigureAwait(false);
    }

    public bool CanAddress(string ecuId) =>
        EcuDiscoveryMapping.TryGetCanAddress(ecuId, _options.IsExtendedId, out _, out _);

    /// <summary>Uses the physical identifiers of the ECU; timeouts and padding stay as configured.</summary>
    public async Task<OperationResult<byte[]>> SendToEcuAsync(
        string ecuId, byte[] request, TimeSpan timeout, CancellationToken ct)
    {
        var channel = _channel;
        if (_transport is null || channel is null)
        {
            return Result<byte[]>(OperationStatus.NotConnected, null, "No channel is open.", "NotConnected");
        }

        if (!EcuDiscoveryMapping.TryGetCanAddress(
                ecuId, _options.IsExtendedId, out var requestId, out var responseId))
        {
            return Result<byte[]>(
                OperationStatus.Unsupported, null, $"'{ecuId}' is not an addressable CAN ECU.", "UnknownEcu");
        }

        var options = _options with
        {
            RequestId = requestId,
            ResponseId = responseId,
            PaddingByte = _options.PaddingByte ?? Obd2CanIds.PaddingByte,
        };
        var transport = new IsoTpTransport(channel, options, _time);
        return await ExchangeAsync(transport, request, timeout, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends one functional OBD-II request and lists the ECUs that answer. The identifier size (11 or 29 bit)
    /// is the one the adapter was configured with. Nothing else may use this adapter meanwhile;
    /// <c>VciConnectionManager</c> serialises the calls.
    /// </summary>
    public async Task<OperationResult<IReadOnlyList<DiscoveredEcu>>> DiscoverEcusAsync(
        TimeSpan listenWindow, CancellationToken ct)
    {
        var channel = _channel;
        if (_transport is null || channel is null)
        {
            return Result<IReadOnlyList<DiscoveredEcu>>(
                OperationStatus.NotConnected, null, "No channel is open.", "NotConnected");
        }

        var found = await new Obd2CanEcuDiscovery(channel, _time, _options.IsExtendedId)
            .DiscoverAsync(listenWindow, ct)
            .ConfigureAwait(false);
        IReadOnlyList<DiscoveredEcu>? ecus = found.Value?
            .Select(a => EcuDiscoveryMapping.FromCanAddress(a.RequestId, a.ResponseId, _simulated))
            .Select(e => e with { IsReadable = CanAddress(e.EcuId) })
            .ToArray();
        return Result(found.Status, ecus, found.Message, found.ErrorCode);
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await CloseAsync().ConfigureAwait(false);
    }

    private static async ValueTask ReleaseAsync(ICanChannel? channel)
    {
        switch (channel)
        {
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
        }
    }

    private async Task<OperationResult<byte[]>> ExchangeAsync(
        IsoTpTransport transport, byte[] request, TimeSpan timeout, CancellationToken ct)
    {
        if (request is null)
        {
            return Result<byte[]>(OperationStatus.Failed, null, "A request is required.", "InvalidArgument");
        }

        var exchange = await transport.ExchangeAsync(request, timeout, ct).ConfigureAwait(false);
        return Result(exchange.Status, exchange.Value, exchange.Message, exchange.ErrorCode);
    }

    private async ValueTask CloseAsync()
    {
        var channel = _channel;
        _channel = null;
        _transport = null;
        await ReleaseAsync(channel).ConfigureAwait(false);
    }

    private OperationResult<T> Result<T>(OperationStatus status, T? data, string? message, string? errorCode) =>
        new(status, data, message, errorCode, _time.GetUtcNow(), _simulated);
}
