using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Adapters.Vci.J2534;

/// <summary>
/// A real J2534 driver: the DLL named in the registry, loaded with NativeLibrary and called through function
/// pointers (stdcall, 32-bit unsigned long). Windows only. Most J2534 drivers are 32-bit DLLs and cannot be loaded
/// by a 64-bit process: the application then has to run as a 32-bit process. Not tested with a real driver.
/// </summary>
public sealed class J2534DllApi : IJ2534Api
{
    private const int Slots = 16;
    private const int TextBytes = 256;

    private readonly IntPtr _library;
    private readonly OpenFn _open;
    private readonly CloseFn _close;
    private readonly ConnectFn _connect;
    private readonly DisconnectFn _disconnect;
    private readonly ReadFn _read;
    private readonly WriteFn _write;
    private readonly StartFilterFn _startFilter;
    private readonly IoctlFn _ioctl;
    private readonly GetLastErrorFn _getLastError;
    private readonly IntPtr _native;
    private readonly byte[] _scratch = new byte[J2534MessageCodec.StructSize];
    private int _disposed;

    private J2534DllApi(IntPtr library)
    {
        _library = library;
        _open = Export<OpenFn>(library, "PassThruOpen");
        _close = Export<CloseFn>(library, "PassThruClose");
        _connect = Export<ConnectFn>(library, "PassThruConnect");
        _disconnect = Export<DisconnectFn>(library, "PassThruDisconnect");
        _read = Export<ReadFn>(library, "PassThruReadMsgs");
        _write = Export<WriteFn>(library, "PassThruWriteMsgs");
        _startFilter = Export<StartFilterFn>(library, "PassThruStartMsgFilter");
        _ioctl = Export<IoctlFn>(library, "PassThruIoctl");
        _getLastError = Export<GetLastErrorFn>(library, "PassThruGetLastError");
        _native = Marshal.AllocHGlobal(Slots * J2534MessageCodec.StructSize);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int OpenFn(IntPtr name, out uint deviceId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CloseFn(uint deviceId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ConnectFn(uint deviceId, uint protocolId, uint flags, uint baudRate, out uint channelId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DisconnectFn(uint channelId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadFn(uint channelId, IntPtr messages, ref uint count, uint timeout);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int WriteFn(uint channelId, IntPtr messages, ref uint count, uint timeout);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StartFilterFn(
        uint channelId, uint filterType, IntPtr mask, IntPtr pattern, IntPtr flowControl, out uint filterId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int IoctlFn(uint channelId, uint ioctlId, IntPtr input, IntPtr output);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetLastErrorFn(IntPtr text);

    /// <summary>Loads the driver DLL. Throws <see cref="IOException"/> with the reason when that is not possible.</summary>
    public static J2534DllApi Load(string libraryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryPath);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("J2534 drivers are Windows DLLs.");
        }

        IntPtr library;
        try
        {
            library = NativeLibrary.Load(libraryPath);
        }
        catch (BadImageFormatException ex)
        {
            var bits = Environment.Is64BitProcess ? "64" : "32";
            throw new IOException(
                $"'{libraryPath}' cannot be loaded by this {bits}-bit process (most J2534 drivers are 32-bit): {ex.Message}",
                ex);
        }
        catch (Exception ex) when (ex is DllNotFoundException or ArgumentException)
        {
            throw new IOException($"The J2534 driver '{libraryPath}' cannot be loaded: {ex.Message}", ex);
        }

        try
        {
            return new J2534DllApi(library);
        }
        catch
        {
            NativeLibrary.Free(library);
            throw;
        }
    }

    public int Open(out uint deviceId) => _open(IntPtr.Zero, out deviceId);

    public int Close(uint deviceId) => _close(deviceId);

    public int Connect(uint deviceId, uint protocolId, uint flags, uint baudRate, out uint channelId) =>
        _connect(deviceId, protocolId, flags, baudRate, out channelId);

    public int Disconnect(uint channelId) => _disconnect(channelId);

    public int ReadMsgs(
        uint channelId, uint protocolId, int maxMessages, uint timeoutMs, List<J2534Message> received)
    {
        ArgumentNullException.ThrowIfNull(received);
        var max = Math.Clamp(maxMessages, 1, Slots);
        const int size = J2534MessageCodec.StructSize;

        // The driver fills the slots; each starts with the protocol id and an otherwise empty header.
        var header = new byte[J2534MessageCodec.HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), protocolId);
        for (var i = 0; i < max; i++)
        {
            Marshal.Copy(header, 0, IntPtr.Add(_native, i * size), header.Length);
        }

        var count = (uint)max;
        var status = _read(channelId, _native, ref count, timeoutMs);
        for (var i = 0; i < Math.Min(count, (uint)max); i++)
        {
            var slot = IntPtr.Add(_native, i * size);
            Marshal.Copy(slot, header, 0, header.Length);
            var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16, 4));
            if (dataSize > J2534MessageCodec.MaxData)
            {
                continue;
            }

            var raw = new byte[J2534MessageCodec.HeaderSize + (int)dataSize];
            Marshal.Copy(slot, raw, 0, raw.Length);
            if (J2534MessageCodec.TryRead(raw, out var message))
            {
                received.Add(message);
            }
        }

        return status;
    }

    public int WriteMsg(uint channelId, J2534Message message, uint timeoutMs)
    {
        J2534MessageCodec.Write(message, _scratch);
        Marshal.Copy(_scratch, 0, _native, J2534MessageCodec.StructSize);
        uint count = 1;
        var status = _write(channelId, _native, ref count, timeoutMs);
        return status == J2534Status.NoError && count < 1 ? J2534Status.Timeout : status;
    }

    public int StartPassAllFilter(uint channelId, uint protocolId, uint txFlags, out uint filterId)
    {
        var filter = new J2534Message(protocolId, 0, txFlags, new byte[4]);
        var memory = Marshal.AllocHGlobal(2 * J2534MessageCodec.StructSize);
        try
        {
            J2534MessageCodec.Write(filter, _scratch);
            Marshal.Copy(_scratch, 0, memory, J2534MessageCodec.StructSize);
            Marshal.Copy(_scratch, 0, IntPtr.Add(memory, J2534MessageCodec.StructSize), J2534MessageCodec.StructSize);
            return _startFilter(
                channelId,
                J2534Constants.FilterTypePass,
                memory,
                IntPtr.Add(memory, J2534MessageCodec.StructSize),
                IntPtr.Zero,
                out filterId);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    public int ClearRxBuffer(uint channelId) =>
        _ioctl(channelId, J2534Constants.IoctlClearRxBuffer, IntPtr.Zero, IntPtr.Zero);

    public string GetLastError()
    {
        var text = Marshal.AllocHGlobal(TextBytes);
        try
        {
            Marshal.WriteByte(text, 0, 0);
            _getLastError(text);
            Marshal.WriteByte(text, TextBytes - 1, 0);
            return Marshal.PtrToStringAnsi(text) ?? string.Empty;
        }
        catch (Exception ex) when (ex is SEHException or AccessViolationException or MarshalDirectiveException)
        {
            return string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(text);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Marshal.FreeHGlobal(_native);
        NativeLibrary.Free(_library);
    }

    private static T Export<T>(IntPtr library, string name)
        where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(library, name, out var address))
        {
            throw new IOException($"The J2534 driver does not export {name}.");
        }

        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }
}
