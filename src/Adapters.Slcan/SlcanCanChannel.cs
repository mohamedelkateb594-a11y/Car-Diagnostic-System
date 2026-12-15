using System.IO.Ports;
using System.Text;
using System.Threading.Channels;
using Diagnostic.Protocols;

namespace Adapters.Slcan;

public enum SlcanBitrate
{
    Kbps250 = 5,
    Kbps500 = 6,
}

/// <summary>
/// <see cref="ICanChannel"/> over a serial SLCAN adapter. One background task reads the link, so that a
/// cancelled receive ends at once and never takes a later frame, whatever the serial driver does.
/// </summary>
public sealed class SlcanCanChannel : ICanChannel, IAsyncDisposable
{
    private const char Bell = '\a';
    private const int MaxLineLength = 64;
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(100);

    private readonly Stream _stream;
    private readonly IDisposable? _owner;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    // A null frame means that the adapter rejected a command. Old frames are dropped on a busy bus.
    private readonly Channel<CanFrame?> _received = Channel.CreateBounded<CanFrame?>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest });

    private readonly Task _pump;
    private bool _disposed;

    private SlcanCanChannel(Stream stream, IDisposable? owner)
    {
        _stream = stream;
        _owner = owner;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Opens the adapter on a serial port, for example COM5 or /dev/ttyACM0.</summary>
    public static SlcanCanChannel OpenSerial(string portName, SlcanBitrate bitrate, int serialBaudRate = 115200)
    {
        var port = new SerialPort(portName, serialBaudRate);
        try
        {
            port.Open();
            return Open(port.BaseStream, bitrate, port);
        }
        catch
        {
            port.Dispose();
            throw;
        }
    }

    /// <summary>Sets the bit rate and opens the CAN side of an adapter behind <paramref name="stream"/>.</summary>
    public static SlcanCanChannel Open(Stream stream, SlcanBitrate bitrate, IDisposable? owner = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!Enum.IsDefined(bitrate))
        {
            throw new ArgumentOutOfRangeException(nameof(bitrate));
        }

        var channel = new SlcanCanChannel(stream, owner);
        try
        {
            // Closing a closed channel is answered with BEL, which is discarded here.
            channel.Write("C\r");
            Thread.Sleep(Settle);
            channel.Drain();
            channel.Write($"S{(int)bitrate}\r");
            channel.Write("O\r");
            Thread.Sleep(Settle);
            while (channel._received.Reader.TryRead(out var frame))
            {
                if (frame is null)
                {
                    throw new IOException("The adapter rejected the bit rate or open command.");
                }
            }

            return channel;
        }
        catch
        {
            channel._stop.Cancel();
            stream.Dispose();
            throw;
        }
    }

    public async Task SendAsync(CanFrame frame, CancellationToken ct)
    {
        var bytes = Encoding.ASCII.GetBytes(SlcanCodec.Encode(frame));
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<CanFrame> ReceiveAsync(CancellationToken ct) =>
        await _received.Reader.ReadAsync(ct).ConfigureAwait(false)
        ?? throw new IOException("The adapter rejected a command.");

    public Task DiscardReceivedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Drain();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            Write("C\r");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            // The adapter may already be unplugged.
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _stream.DisposeAsync().ConfigureAwait(false);
        _owner?.Dispose();

        // A serial driver that ignores both must not block the caller.
        await Task.WhenAny(_pump, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
    }

    private void Write(string command)
    {
        var bytes = Encoding.ASCII.GetBytes(command);
        _stream.Write(bytes, 0, bytes.Length);
        _stream.Flush();
    }

    private void Drain()
    {
        while (_received.Reader.TryRead(out _))
        {
        }
    }

    private async Task PumpAsync()
    {
        var buffer = new byte[256];
        var line = new StringBuilder();
        Exception? failure = null;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var read = await _stream.ReadAsync(buffer.AsMemory(), _stop.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                foreach (var c in buffer.Take(read).Select(b => (char)b))
                {
                    if (c == Bell)
                    {
                        line.Clear();
                        _received.Writer.TryWrite(null);
                    }
                    else if (c == '\r')
                    {
                        if (SlcanCodec.TryDecode(line.ToString(), out var frame))
                        {
                            _received.Writer.TryWrite(frame);
                        }

                        line.Clear();
                    }
                    else if (line.Length <= MaxLineLength)
                    {
                        line.Append(c);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        _received.Writer.TryComplete(new IOException("The SLCAN link was closed.", failure));
    }
}
