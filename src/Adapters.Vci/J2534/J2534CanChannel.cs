using System.Threading.Channels;
using Diagnostic.Protocols;

namespace Adapters.Vci.J2534;

/// <summary>Settings of a J2534 CAN channel. The bit rate is not detected.</summary>
public sealed record J2534Options
{
    /// <summary>CAN bit rate in bit/s. 500000 is common for OBD-II; 250000 is the other one in use.</summary>
    public uint BaudRate { get; init; } = 500_000;

    /// <summary>Ask the driver for both 11-bit and 29-bit identifiers. Falls back to 11-bit when it refuses.</summary>
    public bool Accept29BitIds { get; init; } = true;
}

/// <summary>
/// <see cref="ICanChannel"/> over one J2534 device: PassThruOpen, a raw CAN channel, pass-all filters. A reader
/// thread polls the driver, skips copies of transmitted frames and queues the rest, so a cancelled receive ends at
/// once and never takes a later frame. When the driver reports that the device is gone, or a call fails for a
/// reason other than an empty or overflowing buffer, the link is marked down (<see cref="IsLinkUp"/>) and the
/// next receive fails, so the connection supervisor can reconnect. Opening can take seconds with some drivers.
/// </summary>
public sealed class J2534CanChannel : ICanChannel, ICanChannelLinkState, IAsyncDisposable
{
    private const int ReadBatch = 16;
    private const uint WriteTimeoutMs = 50;

    private readonly IJ2534Api _api;
    private readonly object _io = new();
    private readonly Channel<CanFrame> _received = Channel.CreateBounded<CanFrame>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });

    private readonly Thread _reader;
    private uint _deviceId;
    private uint _channelId;
    private bool _deviceOpen;
    private bool _channelOpen;
    private volatile bool _stop;
    private volatile bool _linkUp = true;
    private int _disposed;

    /// <summary>Opens the device and the channel. The channel owns <paramref name="api"/> and disposes it.</summary>
    /// <exception cref="J2534Exception">A driver function failed; the api is disposed.</exception>
    public J2534CanChannel(IJ2534Api api, J2534Options? options = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        var settings = options ?? new J2534Options();
        try
        {
            Check(_api.Open(out _deviceId), "PassThruOpen");
            _deviceOpen = true;

            var flags = settings.Accept29BitIds ? J2534Constants.ConnectCanIdBoth : 0u;
            var status = _api.Connect(_deviceId, J2534Constants.ProtocolCan, flags, settings.BaudRate, out _channelId);
            if (status != J2534Status.NoError
                && flags != 0
                && status is J2534Status.NotSupported or J2534Status.InvalidFlags)
            {
                // The driver does not accept both identifier sizes: 11-bit only.
                flags = 0;
                status = _api.Connect(_deviceId, J2534Constants.ProtocolCan, 0, settings.BaudRate, out _channelId);
            }

            Check(status, "PassThruConnect");
            _channelOpen = true;
            Supports29BitIds = flags != 0;

            Check(
                _api.StartPassAllFilter(_channelId, J2534Constants.ProtocolCan, 0, out _),
                "PassThruStartMsgFilter");
            if (Supports29BitIds
                && _api.StartPassAllFilter(
                    _channelId, J2534Constants.ProtocolCan, J2534Constants.TxCan29BitId, out _) != J2534Status.NoError)
            {
                Supports29BitIds = false;
            }

            _api.ClearRxBuffer(_channelId);
        }
        catch
        {
            CloseQuietly();
            _api.Dispose();
            throw;
        }

        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "J2534 CAN reader" };
        _reader.Start();
    }

    /// <summary>False when the driver refused 29-bit identifiers: only 11-bit vehicles can be reached.</summary>
    public bool Supports29BitIds { get; private set; }

    public bool IsLinkUp => _linkUp;

    public Task SendAsync(CanFrame frame, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        try
        {
            var message = J2534CanFrames.ToMessage(frame);
            lock (_io)
            {
                ThrowIfUnavailable();
                var status = _api.WriteMsg(_channelId, message, WriteTimeoutMs);
                if (status != J2534Status.NoError)
                {
                    if (status == J2534Status.DeviceNotConnected)
                    {
                        _linkUp = false;
                    }

                    throw new J2534Exception("PassThruWriteMsgs", status, _api.GetLastError());
                }
            }

            return Task.CompletedTask;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return Task.FromException(ex);
        }
    }

    public async Task<CanFrame> ReceiveAsync(CancellationToken ct)
    {
        try
        {
            return await _received.Reader.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (ChannelClosedException ex)
        {
            throw ex.InnerException is { } inner
                ? new IOException($"The J2534 device failed: {inner.Message}", inner)
                : new ObjectDisposedException(nameof(J2534CanChannel));
        }
    }

    public Task DiscardReceivedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_io)
        {
            if (_linkUp && Volatile.Read(ref _disposed) == 0)
            {
                _api.ClearRxBuffer(_channelId);
            }

            // The reader queues frames only while it holds the same lock, so none slips in between.
            while (_received.Reader.TryRead(out _))
            {
            }
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        _stop = true;
        _reader.Join(TimeSpan.FromSeconds(2));
        lock (_io)
        {
            CloseQuietly();
        }

        _api.Dispose();
        _received.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    private void Check(int status, string function)
    {
        if (status != J2534Status.NoError)
        {
            throw new J2534Exception(function, status, _api.GetLastError());
        }
    }

    private void ThrowIfUnavailable()
    {
        if (Volatile.Read(ref _disposed) != 0 || !_linkUp)
        {
            throw new IOException("The J2534 device is not available.");
        }
    }

    // Disconnect, then close, each at most once; a failing driver must not stop the release.
    private void CloseQuietly()
    {
        if (_channelOpen)
        {
            _channelOpen = false;
            TryCall(() => _api.Disconnect(_channelId));
        }

        if (_deviceOpen)
        {
            _deviceOpen = false;
            TryCall(() => _api.Close(_deviceId));
        }
    }

    private static void TryCall(Func<int> call)
    {
        try
        {
            call();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // Release must go on.
        }
    }

    private void ReadLoop()
    {
        var batch = new List<J2534Message>(ReadBatch);
        try
        {
            while (!_stop)
            {
                int status;
                var queued = 0;
                lock (_io)
                {
                    batch.Clear();
                    status = _api.ReadMsgs(_channelId, J2534Constants.ProtocolCan, ReadBatch, 0, batch);
                    foreach (var message in batch)
                    {
                        if (J2534CanFrames.TryFromMessage(message, out var frame))
                        {
                            _received.Writer.TryWrite(frame);
                            queued++;
                        }
                    }
                }

                if (status is J2534Status.NoError or J2534Status.BufferEmpty or J2534Status.Timeout
                    or J2534Status.BufferOverflow)
                {
                    if (batch.Count == 0)
                    {
                        Thread.Sleep(1);
                    }

                    continue;
                }

                _linkUp = false;
                _received.Writer.TryComplete(
                    new J2534Exception("PassThruReadMsgs", status, _api.GetLastError()));
                return;
            }

            _received.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            _linkUp = false;
            _received.Writer.TryComplete(ex);
        }
    }
}
