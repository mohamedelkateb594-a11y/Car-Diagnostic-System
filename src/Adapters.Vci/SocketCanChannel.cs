using System.Threading.Channels;
using Diagnostic.Protocols;

namespace Adapters.Vci;

/// <summary>
/// <see cref="ICanChannel"/> on a Linux SocketCAN interface (real or virtual). The bit rate belongs to the
/// interface and is set by the system, for example <c>ip link set can0 type can bitrate 500000</c>.
/// A background reader means a cancelled receive ends at once and never takes a later frame.
/// </summary>
public sealed class SocketCanChannel : ICanChannel, ICanChannelLinkState, IAsyncDisposable
{
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(1);

    private readonly int _fd;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _writeLock = new();

    // Old frames are dropped on a busy bus.
    private readonly Channel<CanFrame> _received = Channel.CreateBounded<CanFrame>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest });

    private readonly Task _pump;
    private volatile bool _linkUp = true;
    private int _disposed;

    public SocketCanChannel(string interfaceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interfaceName);
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("SocketCAN needs Linux.");
        }

        _fd = SocketCanNative.Open(interfaceName);
        _pump = Task.Factory.StartNew(
            Pump, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public bool IsLinkUp => _linkUp;

    public Task SendAsync(CanFrame frame, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        try
        {
            var raw = SocketCanFrameCodec.Encode(frame);
            lock (_writeLock)
            {
                if (Volatile.Read(ref _disposed) != 0 || !_linkUp)
                {
                    throw new IOException("The CAN interface is not available.");
                }

                if (SocketCanNative.Write(_fd, raw, (nuint)raw.Length) != raw.Length)
                {
                    var errno = SocketCanNative.LastError();
                    _linkUp &= errno is not (SocketCanNative.Enodev or SocketCanNative.Enetdown);
                    throw SocketCanNative.Error("Sending a CAN frame", errno);
                }
            }

            return Task.CompletedTask;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return Task.FromException(ex);
        }
    }

    public async Task<CanFrame> ReceiveAsync(CancellationToken ct) =>
        await _received.Reader.ReadAsync(ct).ConfigureAwait(false);

    public Task DiscardReceivedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        while (_received.Reader.TryRead(out _))
        {
        }

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);

        // The reader polls every 100 ms, so it ends quickly. The descriptor is closed only after that.
        await Task.WhenAny(_pump, Task.Delay(StopWait)).ConfigureAwait(false);
        lock (_writeLock)
        {
            _ = SocketCanNative.Close(_fd);
        }

        _linkUp = false;
        _received.Writer.TryComplete(new IOException("The CAN channel was closed."));
        _stop.Dispose();
    }

    private void Pump()
    {
        var buffer = new byte[SocketCanFrameCodec.FrameSize];
        Exception? failure = null;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var poll = new SocketCanNative.PollFd { Fd = _fd, Events = SocketCanNative.PollIn };
                var ready = SocketCanNative.Poll(ref poll, 1, 100);
                if (ready < 0)
                {
                    var errno = SocketCanNative.LastError();
                    if (errno == SocketCanNative.Eintr)
                    {
                        continue;
                    }

                    throw SocketCanNative.Error("Waiting for CAN frames", errno);
                }

                if (ready == 0)
                {
                    continue;
                }

                if ((poll.Revents & (SocketCanNative.PollErr | SocketCanNative.PollHup | SocketCanNative.PollNval)) != 0
                    && (poll.Revents & SocketCanNative.PollIn) == 0)
                {
                    throw new IOException("The CAN interface went down.");
                }

                var read = SocketCanNative.Read(_fd, buffer, (nuint)buffer.Length);
                if (read < 0)
                {
                    var errno = SocketCanNative.LastError();
                    if (errno is SocketCanNative.Eintr or SocketCanNative.Eagain)
                    {
                        continue;
                    }

                    throw SocketCanNative.Error("Reading a CAN frame", errno);
                }

                if (read == buffer.Length && SocketCanFrameCodec.TryDecode(buffer, out var frame))
                {
                    _received.Writer.TryWrite(frame);
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex;
            _linkUp = false;
        }

        _received.Writer.TryComplete(failure ?? new IOException("The CAN channel was closed."));
    }
}
