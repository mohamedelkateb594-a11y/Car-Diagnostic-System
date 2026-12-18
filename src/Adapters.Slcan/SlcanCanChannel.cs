using System.IO.Ports;
using System.Text;
using System.Threading.Channels;
using Diagnostic.Protocols;

namespace Adapters.Slcan;

public enum SlcanBitrate { Kbps250 = 5, Kbps500 = 6 }

/// <summary>SLCAN serial CAN channel. No real hardware validation is implied.</summary>
public sealed class SlcanCanChannel : ICanChannel, IAsyncDisposable
{
    private const char Bell = '\\a';
    private const int MaxLineLength = 64;
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(100);
    private readonly Stream _stream;
    private readonly IDisposable? _owner;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Channel<CanFrame?> _received = Channel.CreateBounded<CanFrame?>(
        new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task _pump;
    private int _linkUp = 1;
    private int _disposed;

    private SlcanCanChannel(Stream stream, IDisposable? owner)
    {
        _stream = stream;
        _owner = owner;
        _pump = Task.Run(PumpAsync);
    }

    public bool IsLinkUp => Volatile.Read(ref _linkUp) == 1;

    public static SlcanCanChannel OpenSerial(string portName, SlcanBitrate bitrate, int serialBaudRate = 115200)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        var port = new SerialPort(portName, serialBaudRate);
        try { port.Open(); return Open(port.BaseStream, bitrate, port); }
        catch { port.Dispose(); throw; }
    }

    public static SlcanCanChannel Open(Stream stream, SlcanBitrate bitrate, IDisposable? owner = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!Enum.IsDefined(bitrate)) throw new ArgumentOutOfRangeException(nameof(bitrate));
        var channel = new SlcanCanChannel(stream, owner);
        try
        {
            channel.Write("C\\r");
            Thread.Sleep(Settle);
            channel.Drain();
            channel.Write($"S{(int)bitrate}\\r");
            channel.Write("O\\r");
            Thread.Sleep(Settle);
            while (channel._received.Reader.TryRead(out var frame))
                if (frame is null) throw new IOException("The adapter rejected the bit rate or open command.");
            return channel;
        }
        catch
        {
            Interlocked.Exchange(ref channel._linkUp, 0);
            channel._stop.Cancel();
            stream.Dispose();
            owner?.Dispose();
            throw;
        }
    }

    public async Task SendAsync(CanFrame frame, CancellationToken ct)
    {
        if (!IsLinkUp) throw new IOException("The SLCAN link is closed.");
        var bytes = Encoding.ASCII.GetBytes(SlcanCodec.Encode(frame));
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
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
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _linkUp, 0);
        try { Write("C\\r"); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or ObjectDisposedException) { }
        await _stop.CancelAsync().ConfigureAwait(false);
        await _stream.DisposeAsync().ConfigureAwait(false);
        _owner?.Dispose();
        await Task.WhenAny(_pump, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        _received.Writer.TryComplete();
    }

    private void Write(string command)
    {
        var bytes = Encoding.ASCII.GetBytes(command);
        _stream.Write(bytes, 0, bytes.Length);
        _stream.Flush();
    }

    private void Drain() { while (_received.Reader.TryRead(out _)) { } }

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
                if (read == 0) break;
                foreach (var c in buffer.Take(read).Select(b => (char)b))
                {
                    if (c == Bell) { line.Clear(); _received.Writer.TryWrite(null); }
                    else if (c == '\\r')
                    {
                        if (SlcanCodec.TryDecode(line.ToString(), out var frame)) _received.Writer.TryWrite(frame);
                        line.Clear();
                    }
                    else if (line.Length < MaxLineLength) line.Append(c);
                    else line.Clear();
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { failure = ex; }
        finally
        {
            Interlocked.Exchange(ref _linkUp, 0);
            _received.Writer.TryComplete(failure is null ? null : new IOException("The SLCAN link was closed.", failure));
        }
    }
}
