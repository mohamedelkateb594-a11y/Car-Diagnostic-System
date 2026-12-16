using System.Reflection;
using System.Runtime.InteropServices;

namespace Adapters.Vci.SocketCan;

/// <summary>
/// The few C library calls SocketCAN needs. Linux only; nothing here runs unless a SocketCAN channel is opened.
/// The numeric constants come from the Linux headers (see SOURCES.md).
/// </summary>
internal static class SocketCanNative
{
    internal const int PfCan = 29;
    internal const int SockRaw = 3;
    internal const int CanRaw = 1;
    internal const ulong SiocGifIndex = 0x8933;
    internal const short PollIn = 1;
    internal const int Eintr = 4;
    internal const int Eagain = 11;

    static SocketCanNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(SocketCanNative).Assembly, Resolve);
    }

    [DllImport("libc", SetLastError = true)]
    internal static extern int socket(int domain, int type, int protocol);

    [DllImport("libc", SetLastError = true)]
    internal static extern int ioctl(int fd, ulong request, byte[] argp);

    [DllImport("libc", SetLastError = true)]
    internal static extern int bind(int fd, byte[] addr, uint addrLen);

    [DllImport("libc", SetLastError = true)]
    internal static extern int poll(byte[] fds, ulong nfds, int timeoutMs);

    [DllImport("libc", SetLastError = true)]
    internal static extern nint read(int fd, byte[] buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    internal static extern nint write(int fd, byte[] buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    internal static extern int close(int fd);

    // On glibc systems with development files, libc.so is a linker script and cannot be loaded; libc.so.6 can.
    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != "libc")
        {
            return IntPtr.Zero;
        }

        foreach (var candidate in new[] { "libc.so.6", "libc" })
        {
            if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out var handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }
}
