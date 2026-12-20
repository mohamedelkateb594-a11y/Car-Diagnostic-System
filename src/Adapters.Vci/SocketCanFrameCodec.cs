using System.Diagnostics.CodeAnalysis;
using Diagnostic.Protocols;

namespace Adapters.Vci;

/// <summary>The Linux struct can_frame (16 bytes, host byte order) as used by SocketCAN raw sockets.</summary>
public static class SocketCanFrameCodec
{
    public const int FrameSize = 16;
    private const uint ExtendedFlag = 0x80000000;
    private const uint RemoteFlag = 0x40000000;
    private const uint ErrorFlag = 0x20000000;

    public static byte[] Encode(CanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var maxId = frame.IsExtended ? 0x1FFFFFFFu : 0x7FFu;
        if (frame.Id > maxId || frame.Data.Length > 8)
        {
            throw new ArgumentException("Not a classical CAN frame.", nameof(frame));
        }

        var raw = new byte[FrameSize];
        BitConverter.TryWriteBytes(raw.AsSpan(0, 4), frame.Id | (frame.IsExtended ? ExtendedFlag : 0u));
        raw[4] = (byte)frame.Data.Length;
        frame.Data.CopyTo(raw, 8);
        return raw;
    }

    /// <summary>Remote-request and error frames, and anything malformed, give false.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> raw, [NotNullWhen(true)] out CanFrame? frame)
    {
        frame = null;
        if (raw.Length < FrameSize)
        {
            return false;
        }

        var canId = BitConverter.ToUInt32(raw[..4]);
        var length = raw[4];
        if ((canId & (RemoteFlag | ErrorFlag)) != 0 || length > 8)
        {
            return false;
        }

        var extended = (canId & ExtendedFlag) != 0;
        frame = new CanFrame(canId & (extended ? 0x1FFFFFFFu : 0x7FFu), extended, raw.Slice(8, length).ToArray());
        return true;
    }
}
