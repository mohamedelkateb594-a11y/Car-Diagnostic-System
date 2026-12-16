using System.Runtime.InteropServices;
using System.Threading.Channels;
using Diagnostic.Protocols;

namespace Adapters.Vci.SocketCan;

/// <summary>
/// A raw CAN socket bound to one Linux CAN interface, as an <see cref="ICanChannel"/>. A background thread
/// reads the socket so that a cancelled receive ends at once and takes no frame. Frames sent by this socket are
/// not received by it (the kernel default); other sockets on the same interface see them.
/// </summary>
/// <remarks>
/// The interface has to be up with its bit rate set by the system (for example <c>ip link set can0 up type can
/// bitrate 500000</c>); this class never changes it. Not tested on a physical CAN device.
/// </remarks>
public sealed class SocketCanChannel : ICanChannel, IDisposable
{
    private readonly int _fd;
    private readonly string _interface;
    private readonly Channel<CanFrame> _incoming = Channel.CreateBounded<CanFrame>(
        new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });

    private readonly Thread _reader;
    private readonly object _writeLock = new();
    private volatile bool _stop;
    private int _disposed;

    private SocketCanChannel(int fd, string interfaceName)
    {
        _fd = fd;
        _interface = interfaceName;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = $"SocketCAN {interfaceName}" };
        _reader.Start();
    }

    /// <summary>Opens the interface. Throws <see cref="IOException"/> with the system error number on failure.</summary>
    public static SocketCanChannel Open(string interfaceName)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("SocketCAN is available on Linux only.");
        }

        ValidateName(interfaceName);
        var fd = SocketCanNative.socket(SocketCanNative.PfCan, SocketCanNative.SockRaw, SocketCanNative.CanRaw);
        if (fd < 0)
        {
            throw Failure("creating the CAN socket");
        }

        try
        {
            // struct ifreq: 16 bytes of name, then a union (the interface index is the first int).
            var request = new byte[40];
            System.Text.Encoding.ASCII.GetBytes(interfaceName).CopyTo(request, 0);
            if (SocketCanNative.ioctl(fd, SocketCanNative.SiocGifIndex, request) < 0)
            {
                throw Failure($"finding the interface '{interfaceName}'");
            }

            // struct sockaddr_can: family (2 bytes), 2 bytes of padding, interface index (int), then a union.
            var address = new byte[24];
            BitConverter.TryWriteBytes(address.AsSpan(0, 2), (ushort)SocketCanNative.PfCan);
            BitConverter.TryWriteBytes(address.AsSpan(4, 4), BitConverter.ToInt32(request, 16));
            if (SocketCanNative.bind(fd, address, (uint)address.Length) < 0)
            {
                throw Failure($"binding to '{interfaceName}'");
            }

            return new SocketCanChannel(fd, interfaceName);
        }
        catch
        {
            SocketCanNative.close(fd);
            throw;
        }
    }

    public Task SendAsync(CanFrame frame, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var data = SocketCanFrameCodec.Encode(frame);
            lock (_writeLock)
            {
                if (SocketCanNative.write(_fd, data, (nuint)data.Length) != data.Length)
                {
                    throw Failure($"sending on '{_interface}'");
                }
            }

            return Task.CompletedTask;
        }
        catch (Exception ex)
        {
            return Task.FromException(ex);
        }
    }

    public async Task<CanFrame> ReceiveAsync(CancellationToken ct)
    {
        try
        {
            return await _incoming.Reader.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (ChannelClosedException ex)
        {
            throw ex.InnerException is { } inner
                ? new IOException($"The CAN interface '{_interface}' failed: {inner.Message}", inner)
                : new ObjectDisposedException(nameof(SocketCanChannel));
        }
    }

    public Task DiscardReceivedAsync(CancellationToken ct)
    {
        while (_incoming.Reader.TryRead(out _))
        {
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop = true;
        _reader.Join(TimeSpan.FromSeconds(2));
        SocketCanNative.close(_fd);
        _incoming.Writer.TryComplete();
    }

    private static void ValidateName(string name)
    {
        // Linux interface names are at most 15 characters; this also keeps odd text out of the system calls.
        if (string.IsNullOrEmpty(name)
            || name.Length > 15
            || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
        {
            throw new ArgumentException("Not a valid CAN interface name.", nameof(name));
        }
    }

    private static IOException Failure(string what) =>
        new($"SocketCAN failed while {what}: system error {Marshal.GetLastPInvokeError()}.");

    private void ReadLoop()
    {
        // struct pollfd: fd (int), events (short), revents (short).
        var pollFd = new byte[8];
        BitConverter.TryWriteBytes(pollFd.AsSpan(0, 4), _fd);
        BitConverter.TryWriteBytes(pollFd.AsSpan(4, 2), SocketCanNative.PollIn);
        var buffer = new byte[SocketCanFrameCodec.FrameSize];
        try
        {
            while (!_stop)
            {
                pollFd[6] = 0;
                pollFd[7] = 0;
                var ready = SocketCanNative.poll(pollFd, 1UL, 100);
                if (ready < 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == SocketCanNative.Eintr)
                    {
                        continue;
                    }

                    throw new IOException($"poll failed: system error {error}.");
                }

                if (ready == 0)
                {
                    continue;
                }

                var events = BitConverter.ToInt16(pollFd, 6);
                if ((events & SocketCanNative.PollIn) == 0)
                {
                    throw new IOException($"The CAN interface reported an error (poll events 0x{events:X}).");
                }

                var count = SocketCanNative.read(_fd, buffer, (nuint)buffer.Length);
                if (count < 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error is SocketCanNative.Eintr or SocketCanNative.Eagain)
                    {
                        continue;
                    }

                    throw new IOException($"read failed: system error {error}.");
                }

                if (SocketCanFrameCodec.TryDecode(buffer.AsSpan(0, (int)count), out var frame))
                {
                    _incoming.Writer.TryWrite(frame);
                }
            }

            _incoming.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            _incoming.Writer.TryComplete(ex);
        }
    }
}
