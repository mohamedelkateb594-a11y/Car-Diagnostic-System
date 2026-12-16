using System.Diagnostics.CodeAnalysis;
using Diagnostic.Protocols;

namespace Adapters.Vci.SocketCan;

/// <summary>
/// The 16-byte struct can_frame of the Linux kernel: a 32-bit identifier with flag bits (native byte order), the
/// data length, three bytes that are not used here, and 8 data bytes. See SOURCES.md.
/// </summary>
public static class SocketCanFrameCodec
{
    public const int FrameSize = 16;
    public const uint ExtendedFlag = 0x80000000u;
    public const uint RemoteFlag = 0x40000000u;
    public const uint ErrorFlag = 0x20000000u;
    public const uint ExtendedMask = 0x1FFFFFFFu;
    public const uint StandardMask = 0x7FFu;

    private const int DataOffset = 8;
    private const int LengthOffset = 4;

    public static byte[] Encode(CanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Data.Length > 8)
        {
            throw new ArgumentException("A classical CAN frame holds at most 8 data bytes.", nameof(frame));
        }

        if (frame.Id > (frame.IsExtended ? ExtendedMask : StandardMask))
        {
            throw new ArgumentOutOfRangeException(nameof(frame), "The CAN identifier is out of range.");
        }

        var buffer = new byte[FrameSize];
        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), frame.IsExtended ? frame.Id | ExtendedFlag : frame.Id);
        buffer[LengthOffset] = (byte)frame.Data.Length;
        frame.Data.CopyTo(buffer, DataOffset);
        return buffer;
    }

    /// <summary>
    /// False for a short buffer, a remote-transmission request, an error frame or an impossible length: none of
    /// those is a data frame.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> buffer, [NotNullWhen(true)] out CanFrame? frame)
    {
        frame = null;
        if (buffer.Length < FrameSize)
        {
            return false;
        }

        var raw = BitConverter.ToUInt32(buffer[..4]);
        if ((raw & (RemoteFlag | ErrorFlag)) != 0)
        {
            return false;
        }

        var length = buffer[LengthOffset];
        if (length > 8)
        {
            return false;
        }

        var extended = (raw & ExtendedFlag) != 0;
        frame = new CanFrame(
            raw & (extended ? ExtendedMask : StandardMask),
            extended,
            buffer.Slice(DataOffset, length).ToArray());
        return true;
    }
}
