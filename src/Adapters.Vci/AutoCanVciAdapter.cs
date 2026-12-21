using Adapters.Abstractions;
using Adapters.IsoTp;
using Contracts;
using Diagnostic.Protocols;

namespace Adapters.Vci;

/// <summary>
/// One <see cref="IVciAdapter"/> over every CAN channel that the providers list. Connecting to a channel opens it,
/// finds out whether the vehicle answers with 11-bit or 29-bit identifiers, and then works like
/// <see cref="IsoTpVciAdapter"/> on the first ECU that answered, including addressing every ECU on its own.
/// The bit rate is never guessed here: it belongs to the channel (provider or system setting).
/// </summary>
public sealed class AutoCanVciAdapter : IVciAdapter, IEcuAddressingAdapter
{
    private static readonly TimeSpan DefaultDetectWindow = TimeSpan.FromSeconds(1);

    private readonly ICanChannelSourceProvider[] _providers;
    private readonly TimeSpan _detectWindow;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IsoTpVciAdapter? _inner;
    private ICanChannel? _channel;
    private bool _simulated;
    private bool _disposed;

    public AutoCanVciAdapter(
        IEnumerable<ICanChannelSourceProvider> providers,
        TimeSpan? detectWindow = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToArray();
        _detectWindow = detectWindow ?? DefaultDetectWindow;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>False once the channel reports that the device or interface is gone.</summary>
    public bool IsConnected =>
        _inner is { IsConnected: true } && _channel is not ICanChannelLinkState { IsLinkUp: false };

    public Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<IReadOnlyList<AdapterInfo>>(ct);
        }

        IReadOnlyList<AdapterInfo> adapters = _disposed
            ? []
            : Enumerate().Select(e => ToInfo(e.Source, e.Provider)).ToArray();
        return Task.FromResult(adapters);
    }

    public async Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct)
    {
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Result(OperationStatus.Cancelled, false, "Connection cancelled.", "Cancelled", false);
        }

        try
        {
            return await ConnectCoreAsync(adapterId, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct)
    {
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Result(OperationStatus.Cancelled, false, "Disconnection cancelled.", "Cancelled", _simulated);
        }

        try
        {
            await CloseInnerAsync().ConfigureAwait(false);
            return Result(OperationStatus.Success, true, null, null, _simulated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct) =>
        _inner is { } inner ? inner.SendAsync(request, timeout, ct) : Task.FromResult(NotConnected<byte[]>());

    public bool CanAddress(string ecuId) => _inner is { } inner && inner.CanAddress(ecuId);

    public Task<OperationResult<byte[]>> SendToEcuAsync(
        string ecuId, byte[] request, TimeSpan timeout, CancellationToken ct) =>
        _inner is { } inner
            ? inner.SendToEcuAsync(ecuId, request, timeout, ct)
            : Task.FromResult(NotConnected<byte[]>());

    public Task<OperationResult<IReadOnlyList<DiscoveredEcu>>> DiscoverEcusAsync(
        TimeSpan listenWindow, CancellationToken ct) =>
        _inner is { } inner
            ? inner.DiscoverEcusAsync(listenWindow, ct)
            : Task.FromResult(NotConnected<IReadOnlyList<DiscoveredEcu>>());

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await CloseInnerAsync().ConfigureAwait(false);
    }

    private static AdapterInfo ToInfo(CanChannelSource source, string provider) =>
        new(source.Id, source.DisplayName, "CAN", provider, "unknown", []);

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

    private IEnumerable<(CanChannelSource Source, string Provider)> Enumerate()
    {
        foreach (var provider in _providers)
        {
            IReadOnlyList<CanChannelSource> sources;
            try
            {
                sources = provider.Enumerate();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // One failing provider must not hide the devices of the others.
                continue;
            }

            foreach (var source in sources)
            {
                yield return (source, provider.Name);
            }
        }
    }

    private async Task<OperationResult<bool>> ConnectCoreAsync(string adapterId, CancellationToken ct)
    {
        if (_disposed)
        {
            return Result(OperationStatus.Failed, false, "The adapter was disposed.", "AdapterNotFound", false);
        }

        var matches = Enumerate().Where(e => e.Source.Id == adapterId).ToList();
        if (matches.Count == 0)
        {
            return Result(OperationStatus.Failed, false, "Unknown adapter.", "AdapterNotFound", false);
        }

        var (source, provider) = matches[0];
        await CloseInnerAsync().ConfigureAwait(false);
        ICanChannel? channel = null;
        try
        {
            channel = source.Open();
            var address = await DetectAsync(channel, ct).ConfigureAwait(false);
            if (address is null)
            {
                await ReleaseAsync(channel).ConfigureAwait(false);
                return Result(
                    OperationStatus.Timeout,
                    false,
                    "No ECU answered. Check the ignition, the cable and the bit rate of the channel.",
                    "NoEcuResponse",
                    source.IsSimulated);
            }

            // The channel that found the ECUs is the one the connection uses.
            var pending = channel;
            var inner = new IsoTpVciAdapter(
                ToInfo(source, provider),
                () =>
                {
                    var opened = pending ?? source.Open();
                    pending = null;
                    _channel = opened;
                    return opened;
                },
                address.ToIsoTpOptions(),
                source.IsSimulated,
                _time);
            var connected = await inner.ConnectAsync(adapterId, ct).ConfigureAwait(false);
            if (connected.Status != OperationStatus.Success)
            {
                await inner.DisposeAsync().ConfigureAwait(false);
                return connected;
            }

            _inner = inner;
            _simulated = source.IsSimulated;
            return connected;
        }
        catch (OperationCanceledException)
        {
            await ReleaseAsync(channel).ConfigureAwait(false);
            return Result(OperationStatus.Cancelled, false, "Connection cancelled.", "Cancelled", source.IsSimulated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            await ReleaseAsync(channel).ConfigureAwait(false);
            return Result(
                OperationStatus.TransportError,
                false,
                $"{ex.GetType().Name}: {ex.Message}",
                "ChannelOpenFailed",
                source.IsSimulated);
        }
    }

    /// <summary>The first ECU that answers: with 11-bit identifiers first, then with 29-bit ones.</summary>
    private async Task<Obd2CanEcuAddress?> DetectAsync(ICanChannel channel, CancellationToken ct)
    {
        foreach (var extended in new[] { false, true })
        {
            var found = await new Obd2CanEcuDiscovery(channel, _time, extended)
                .DiscoverAsync(_detectWindow, ct)
                .ConfigureAwait(false);
            if (found.Value is { } list && list.Any())
            {
                return list.First();
            }
        }

        return null;
    }

    private async ValueTask CloseInnerAsync()
    {
        var inner = _inner;
        _inner = null;
        _channel = null;
        if (inner is not null)
        {
            await inner.DisposeAsync().ConfigureAwait(false);
        }
    }

    private OperationResult<T> NotConnected<T>() =>
        Result<T>(OperationStatus.NotConnected, default, "No channel is open.", "NotConnected", _simulated);

    private OperationResult<T> Result<T>(
        OperationStatus status, T? data, string? message, string? errorCode, bool simulated) =>
        new(status, data, message, errorCode, _time.GetUtcNow(), simulated);
}
