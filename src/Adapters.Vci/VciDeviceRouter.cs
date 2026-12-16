using Adapters.Abstractions;
using Contracts;

namespace Adapters.Vci;

/// <summary>A provider that could not list its devices, or a device that was ignored, and why.</summary>
public sealed record VciProviderFailure(string ProviderId, string Message);

/// <summary>
/// One <see cref="IVciAdapter"/> over any number of providers, for the Core's <c>VciConnectionManager</c>.
/// Discovery lists the devices of every provider; connecting builds the adapter of the chosen device and every
/// other call goes to it. ECU discovery and per-ECU addressing are passed on when that adapter supports them,
/// and answer Unsupported otherwise. A provider that fails never hides the devices of the others.
/// </summary>
/// <remarks>
/// The Core serialises all calls, so this class does not lock. One device is connected at a time.
/// </remarks>
public sealed class VciDeviceRouter : IVciAdapter, IEcuAddressingAdapter
{
    private readonly IReadOnlyList<IVciProvider> _providers;
    private readonly VciConnectionSettings _settings;
    private readonly TimeProvider _time;
    private IReadOnlyDictionary<string, Known> _known = new Dictionary<string, Known>();
    private IVciAdapter? _active;
    private VciDeviceDescriptor? _activeDevice;

    public VciDeviceRouter(
        IReadOnlyList<IVciProvider> providers,
        VciConnectionSettings? settings = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers;
        _settings = settings ?? new VciConnectionSettings();
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Problems found by the last <see cref="DiscoverAsync"/>.</summary>
    public IReadOnlyList<VciProviderFailure> LastProviderFailures { get; private set; } = [];

    public bool IsConnected => _active?.IsConnected ?? false;

    /// <summary>The device that is connected, or null.</summary>
    public VciDeviceDescriptor? ConnectedDevice => IsConnected ? _activeDevice : null;

    public async Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var results = await Task.WhenAll(
            _providers.Where(p => p.IsAvailableOnThisPlatform).Select(p => DiscoverProviderAsync(p, ct)))
            .ConfigureAwait(false);

        var known = new Dictionary<string, Known>(StringComparer.Ordinal);
        var failures = new List<VciProviderFailure>();
        foreach (var result in results)
        {
            if (result.Error is not null)
            {
                failures.Add(new VciProviderFailure(result.Provider.ProviderId, result.Error));
            }

            foreach (var device in result.Devices)
            {
                if (device.ProviderId != result.Provider.ProviderId)
                {
                    failures.Add(new VciProviderFailure(
                        result.Provider.ProviderId,
                        $"Device '{device.AdapterId}' carries another provider's id and was ignored."));
                }
                else if (!known.TryAdd(device.AdapterId, new Known(result.Provider, device)))
                {
                    failures.Add(new VciProviderFailure(
                        result.Provider.ProviderId, $"Duplicate device id '{device.AdapterId}' was ignored."));
                }
            }
        }

        _known = known;
        LastProviderFailures = failures;
        return known.Values
            .Select(k => k.Device.ToAdapterInfo())
            .OrderBy(info => info.AdapterId, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return Result(OperationStatus.Cancelled, false, "Connection cancelled.", "Cancelled", false);
        }

        var current = _active;
        if (current is not null)
        {
            if (current.IsConnected)
            {
                var same = string.Equals(_activeDevice?.AdapterId, adapterId, StringComparison.Ordinal);
                return same
                    ? Result(OperationStatus.Success, true, "Already connected.", null, IsActiveSimulated)
                    : Result(
                        OperationStatus.Failed,
                        false,
                        "Disconnect the current device first.",
                        "AdapterBusy",
                        IsActiveSimulated);
            }

            // The link was lost or retired: release it before connecting again.
            await ReleaseActiveAsync().ConfigureAwait(false);
        }

        if (!_known.TryGetValue(adapterId ?? string.Empty, out var entry))
        {
            return Result(OperationStatus.Failed, false, "No device with this id was found.", "AdapterNotFound", false);
        }

        var simulated = entry.Device.IsSimulated;
        IVciAdapter adapter;
        try
        {
            adapter = entry.Provider.CreateAdapter(entry.Device, _settings);
        }
        catch (Exception ex)
        {
            return Result(
                OperationStatus.TransportError, false, $"{ex.GetType().Name}: {ex.Message}", "AdapterCreateFailed", simulated);
        }

        OperationResult<bool> connect;
        try
        {
            connect = await adapter.ConnectAsync(adapterId!, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await DisposeQuietlyAsync(adapter).ConfigureAwait(false);
            return Result(
                OperationStatus.TransportError, false, $"{ex.GetType().Name}: {ex.Message}", "AdapterConnectFailed", simulated);
        }
        catch (OperationCanceledException)
        {
            await DisposeQuietlyAsync(adapter).ConfigureAwait(false);
            return Result(OperationStatus.Cancelled, false, "Connection cancelled.", "Cancelled", simulated);
        }

        if (connect.Status != OperationStatus.Success)
        {
            await DisposeQuietlyAsync(adapter).ConfigureAwait(false);
            return connect;
        }

        _active = adapter;
        _activeDevice = entry.Device;
        return connect;
    }

    public async Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct)
    {
        var active = _active;
        if (active is null)
        {
            return Result(OperationStatus.Success, true, null, null, false);
        }

        var simulated = IsActiveSimulated;
        var result = await active.DisconnectAsync(ct).ConfigureAwait(false);
        if (result.Status == OperationStatus.Success || !active.IsConnected)
        {
            await ReleaseActiveAsync().ConfigureAwait(false);
        }

        return result with { IsSimulated = simulated };
    }

    public Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct)
    {
        var active = _active;
        return active is null || !active.IsConnected
            ? Task.FromResult(NotConnected<byte[]>())
            : active.SendAsync(request, timeout, ct);
    }

    public Task<OperationResult<IReadOnlyList<DiscoveredEcu>>> DiscoverEcusAsync(
        TimeSpan listenWindow, CancellationToken ct)
    {
        var active = _active;
        if (active is null || !active.IsConnected)
        {
            return Task.FromResult(NotConnected<IReadOnlyList<DiscoveredEcu>>());
        }

        return active is IEcuDiscoveryAdapter discovery
            ? discovery.DiscoverEcusAsync(listenWindow, ct)
            : Task.FromResult(Result<IReadOnlyList<DiscoveredEcu>>(
                OperationStatus.Unsupported,
                null,
                "The connected device cannot discover ECUs.",
                "DiscoveryNotSupported",
                IsActiveSimulated));
    }

    public bool CanAddress(string ecuId) =>
        IsConnected && _active is IEcuAddressingAdapter addressing && addressing.CanAddress(ecuId);

    public Task<OperationResult<byte[]>> SendToEcuAsync(
        string ecuId, byte[] request, TimeSpan timeout, CancellationToken ct)
    {
        var active = _active;
        if (active is null || !active.IsConnected)
        {
            return Task.FromResult(NotConnected<byte[]>());
        }

        return active is IEcuAddressingAdapter addressing
            ? addressing.SendToEcuAsync(ecuId, request, timeout, ct)
            : Task.FromResult(Result<byte[]>(
                OperationStatus.Unsupported,
                null,
                "The connected device cannot address single ECUs.",
                "UnknownEcu",
                IsActiveSimulated));
    }

    public async ValueTask DisposeAsync() => await ReleaseActiveAsync().ConfigureAwait(false);

    private bool IsActiveSimulated => _activeDevice?.IsSimulated ?? false;

    private static async Task<ProviderResult> DiscoverProviderAsync(IVciProvider provider, CancellationToken ct)
    {
        try
        {
            var devices = await provider.DiscoverAsync(ct).ConfigureAwait(false);
            return new ProviderResult(provider, devices, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ProviderResult(provider, [], $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static async Task DisposeQuietlyAsync(IVciAdapter adapter)
    {
        try
        {
            await adapter.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Releasing a half-opened device must not hide the original problem.
        }
    }

    private async Task ReleaseActiveAsync()
    {
        var active = _active;
        _active = null;
        _activeDevice = null;
        if (active is not null)
        {
            await DisposeQuietlyAsync(active).ConfigureAwait(false);
        }
    }

    private OperationResult<T> NotConnected<T>() =>
        Result<T>(OperationStatus.NotConnected, default, "No device is connected.", "NotConnected", IsActiveSimulated);

    private OperationResult<T> Result<T>(
        OperationStatus status, T? data, string? message, string? errorCode, bool simulated) =>
        new(status, data, message, errorCode, _time.GetUtcNow(), simulated);

    private sealed record Known(IVciProvider Provider, VciDeviceDescriptor Device);

    private sealed record ProviderResult(
        IVciProvider Provider, IReadOnlyList<VciDeviceDescriptor> Devices, string? Error);
}
