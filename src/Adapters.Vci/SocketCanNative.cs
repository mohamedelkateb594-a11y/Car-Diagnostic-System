// CS0649: the fields of these structs are filled in by the kernel (ioctl, poll), not by this code.
#pragma warning disable CS0649
using System.Runtime.InteropServices;
using System.Text;

namespace Adapters.Vci;

/// <summary>Linux libc calls for a raw CAN socket (PF_CAN, SOCK_RAW, CAN_RAW). Numbers are from the kernel headers.</summary>
internal static class SocketCanNative
{
    internal const int Eintr = 4;
    internal const int Eagain = 11;
    internal const int Enodev = 19;
    internal const int Enetdown = 100;
    internal const short PollIn = 0x001;
    internal const short PollErr = 0x008;
    internal const short PollHup = 0x010;
    internal const short PollNval = 0x020;

    private const int AfCan = 29;
    private const int SockRaw = 3;
    private const int CanRaw = 1;
    private const uint SiocGifIndex = 0x8933;

    [StructLayout(LayoutKind.Sequential)]
    private struct IfReq
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] Name;

        public int Index;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)]
        public byte[] Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SockAddrCan
    {
        public ushort Family;
        public ushort Padding;
        public int IfIndex;
        public ulong Address;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    internal static extern int Poll(ref PollFd fds, nuint count, int timeoutMs);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    internal static extern nint Read(int fd, byte[] buffer, nuint count);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    internal static extern nint Write(int fd, byte[] buffer, nuint count);

    [DllImport("libc", EntryPoint = "close")]
    internal static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "socket", SetLastError = true)]
    private static extern int Socket(int domain, int type, int protocol);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int Ioctl(int fd, nuint request, ref IfReq request2);

    [DllImport("libc", EntryPoint = "bind", SetLastError = true)]
    private static extern int Bind(int fd, ref SockAddrCan address, int length);

    /// <summary>The error number of the last failed call on this thread.</summary>
    internal static int LastError() => Marshal.GetLastPInvokeError();

    internal static IOException Error(string what, int errno) =>
        new($"{what} failed: {Marshal.GetPInvokeErrorMessage(errno)} (errno {errno}).");

    /// <summary>Opens a raw CAN socket bound to one interface, for example can0 or vcan0.</summary>
    internal static int Open(string interfaceName)
    {
        var name = Encoding.ASCII.GetBytes(interfaceName);
        if (name.Length is 0 or > 15)
        {
            throw new ArgumentException("Not a valid interface name.", nameof(interfaceName));
        }

        var fd = Socket(AfCan, SockRaw, CanRaw);
        if (fd < 0)
        {
            throw Error("Creating the CAN socket", LastError());
        }

        try
        {
            var request = new IfReq { Name = new byte[16], Padding = new byte[20] };
            name.CopyTo(request.Name, 0);
            if (Ioctl(fd, SiocGifIndex, ref request) < 0)
            {
                throw Error($"Finding the interface '{interfaceName}'", LastError());
            }

            var address = new SockAddrCan { Family = AfCan, IfIndex = request.Index };
            if (Bind(fd, ref address, Marshal.SizeOf<SockAddrCan>()) < 0)
            {
                throw Error($"Binding to '{interfaceName}'", LastError());
            }

            return fd;
        }
        catch
        {
            _ = Close(fd);
            throw;
        }
    }
}
