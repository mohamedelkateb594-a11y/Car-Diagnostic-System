using Contracts;

namespace Diagnostic.Core;

/// <summary>
/// Sends TesterPresent periodically so that a long diagnostic operation does not let the ECU leave its
/// session. Each ping goes through <see cref="UdsReader"/>, so it waits for the connection gate instead of
/// overlapping another exchange, and a ping that fails never stops the loop. The loop ends on
/// <see cref="StopAsync"/>, on dispose, or when the connection is gone (NotConnected).
/// </summary>
/// <remarks>
/// The interval is a temporary engineering value chosen by the caller: the session timeout (S3server) of the
/// ECU was not verified. Choose an interval well below it. Any other diagnostic request also keeps the
/// session alive (py-uds, see SOURCES.md), so pings only matter while the bus would otherwise be idle.
/// </remarks>
public sealed class TesterPresentKeepAlive : IAsyncDisposable
{
    private readonly UdsReader _reader;
    private readonly TimeSpan _interval;
    private readonly TimeProvider _time;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _sent;
    private int _failed;
    private int _consecutiveFailures;
    private int _lastStatus = -1;

    public TesterPresentKeepAlive(UdsReader reader, TimeSpan interval, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "The interval must be positive.");
        }

        _reader = reader;
        _interval = interval;
        _time = timeProvider ?? TimeProvider.System;
    }

    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>Pings that completed, successful or not.</summary>
    public int Sent => Volatile.Read(ref _sent);

    public int Failed => Volatile.Read(ref _failed);

    public int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);

    public OperationStatus? LastStatus
    {
        get
        {
            var value = Volatile.Read(ref _lastStatus);
            return value < 0 ? null : (OperationStatus)value;
        }
    }

    /// <summary>Starts the loop once. The first ping is sent after one interval.</summary>
    public void Start()
    {
        if (_loop is not null)
        {
            throw new InvalidOperationException("The keep-alive was already started.");
        }

        _cts = new CancellationTokenSource();
        _loop = RunAsync(_cts.Token);
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        var loop = _loop;
        if (cts is null || loop is null)
        {
            return;
        }

        await cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when stopping.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts?.Dispose();
        _cts = null;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_interval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var result = await _reader.TesterPresentAsync(ct).ConfigureAwait(false);
                if (result.Status == OperationStatus.Cancelled)
                {
                    return;
                }

                Interlocked.Increment(ref _sent);
                Volatile.Write(ref _lastStatus, (int)result.Status);
                if (result.Status == OperationStatus.Success)
                {
                    Volatile.Write(ref _consecutiveFailures, 0);
                }
                else
                {
                    Interlocked.Increment(ref _failed);
                    Interlocked.Increment(ref _consecutiveFailures);
                }

                if (result.Status == OperationStatus.NotConnected)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }
}
