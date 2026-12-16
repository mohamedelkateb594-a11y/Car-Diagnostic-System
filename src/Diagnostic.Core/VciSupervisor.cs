using Contracts;

namespace Diagnostic.Core;

public enum VciConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Failed,
}

/// <summary>How a lost connection is retried: the delay doubles from the initial one up to the maximum.</summary>
public sealed class ReconnectPolicy
{
    public int MaxAttempts { get; init; } = 5;

    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How often the connection is checked.</summary>
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Connects through a <see cref="VciConnectionManager"/>, watches the connection, and reconnects the adapter when it
/// is lost (cable pulled, interface down). Every step goes to the <see cref="ConnectionLog"/>.
/// After a reconnect the adapter works again, but the old diagnostic session does not: its connection is gone.
/// The owner starts a new session when <see cref="Reconnected"/> is raised.
/// Disconnecting on purpose stops the watching, so a deliberate disconnect is never undone.
/// </summary>
public sealed class VciSupervisor : IAsyncDisposable
{
    private readonly VciConnectionManager _manager;
    private readonly ConnectionLog _log;
    private readonly ReconnectPolicy _policy;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private CancellationTokenSource? _monitorCts;
    private Task? _monitor;
    private string? _target;
    private int _state;

    public VciSupervisor(VciConnectionManager manager, ConnectionLog log, ReconnectPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(log);
        _manager = manager;
        _log = log;
        _policy = policy ?? new ReconnectPolicy();
    }

    public VciConnectionState State => (VciConnectionState)Volatile.Read(ref _state);

    /// <summary>Raised on a background thread.</summary>
    public event EventHandler<VciConnectionState>? StateChanged;

    /// <summary>Raised on a background thread after a lost connection was restored.</summary>
    public event EventHandler? Reconnected;

    public async Task<OperationResult<AdapterInfo>> ConnectAsync(string adapterId, CancellationToken ct)
    {
        try
        {
            await _operation.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Results.Cancelled<AdapterInfo>(_manager.Time, false);
        }

        try
        {
            await StopMonitorAsync().ConfigureAwait(false);
            SetState(VciConnectionState.Connecting);
            var result = await _manager.ConnectAsync(adapterId, ct).ConfigureAwait(false);
            if (result.Status == OperationStatus.Success)
            {
                _target = adapterId;
                SetState(VciConnectionState.Connected);
                StartMonitor();
            }
            else
            {
                _target = null;
                SetState(result.Status == OperationStatus.Cancelled
                    ? VciConnectionState.Disconnected
                    : VciConnectionState.Failed);
                _log.Add(
                    ConnectionLogLevel.Error,
                    "ConnectFailed",
                    $"'{adapterId}': {result.Status} {result.ErrorCode}. {result.Message}");
            }

            return result;
        }
        finally
        {
            _operation.Release();
        }
    }

    public async Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct)
    {
        try
        {
            await _operation.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Results.Cancelled<bool>(_manager.Time, false);
        }

        try
        {
            await StopMonitorAsync().ConfigureAwait(false);
            _target = null;
            var result = await _manager.DisconnectAsync(ct).ConfigureAwait(false);
            SetState(VciConnectionState.Disconnected);
            return result;
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <summary>Stops watching. The connection itself stays as it is.</summary>
    public async ValueTask DisposeAsync() => await StopMonitorAsync().ConfigureAwait(false);

    private void SetState(VciConnectionState state)
    {
        if (Interlocked.Exchange(ref _state, (int)state) != (int)state)
        {
            StateChanged?.Invoke(this, state);
        }
    }

    private void StartMonitor()
    {
        var cts = new CancellationTokenSource();
        _monitorCts = cts;
        _monitor = Task.Run(() => MonitorAsync(cts.Token));
    }

    private async Task StopMonitorAsync()
    {
        var cts = _monitorCts;
        var monitor = _monitor;
        _monitorCts = null;
        _monitor = null;
        if (cts is null)
        {
            return;
        }

        await cts.CancelAsync().ConfigureAwait(false);
        if (monitor is not null)
        {
            await monitor.ConfigureAwait(false);
        }

        cts.Dispose();
    }

    private async Task MonitorAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(_policy.CheckInterval, _manager.Time, ct).ConfigureAwait(false);
                var target = _target;
                if (target is null || _manager.IsConnected)
                {
                    continue;
                }

                _log.Add(ConnectionLogLevel.Warning, "ConnectionLost", $"The connection to '{target}' was lost.");
                if (!await ReconnectAsync(target, ct).ConfigureAwait(false))
                {
                    _target = null;
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped on purpose.
        }
    }

    private async Task<bool> ReconnectAsync(string target, CancellationToken ct)
    {
        SetState(VciConnectionState.Reconnecting);
        var delay = _policy.InitialDelay;
        for (var attempt = 1; attempt <= _policy.MaxAttempts; attempt++)
        {
            _log.Add(
                ConnectionLogLevel.Info,
                "ReconnectAttempt",
                $"Attempt {attempt} of {_policy.MaxAttempts} in {delay.TotalSeconds:0.##} s.");
            await Task.Delay(delay, _manager.Time, ct).ConfigureAwait(false);
            var result = await _manager.ConnectAsync(target, ct).ConfigureAwait(false);
            if (result.Status == OperationStatus.Success)
            {
                SetState(VciConnectionState.Connected);
                _log.Add(ConnectionLogLevel.Info, "Reconnected", $"Connected to '{target}' again. Start a new session.");
                Reconnected?.Invoke(this, EventArgs.Empty);
                return true;
            }

            _log.Add(
                ConnectionLogLevel.Warning,
                "ReconnectFailed",
                $"Attempt {attempt}: {result.Status} {result.ErrorCode}. {result.Message}");
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _policy.MaxDelay.Ticks));
        }

        SetState(VciConnectionState.Failed);
        _log.Add(ConnectionLogLevel.Error, "ReconnectGaveUp", $"'{target}' could not be reached again.");
        return false;
    }
}
