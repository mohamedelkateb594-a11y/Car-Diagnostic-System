using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Diagnostic.Protocols;

namespace Adapters.Vci.J2534;

/// <summary>One PASSTHRU_MSG. <see cref="Data"/> is the data field exactly as the driver sees it.</summary>
public sealed record J2534Message(uint ProtocolId, uint RxStatus, uint TxFlags, byte[] Data);

/// <summary>
/// The PASSTHRU_MSG structure: six 32-bit fields (protocol id, rx status, tx flags, timestamp, data size, extra
/// data index) followed by 4128 data bytes, 4152 bytes in all, no padding. Windows is little-endian.
/// </summary>
public static class J2534MessageCodec
{
    public const int HeaderSize = 24;
    public const int MaxData = 4128;
    public const int StructSize = HeaderSize + MaxData;

    public static void Write(J2534Message message, Span<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (destination.Length < StructSize)
        {
            throw new ArgumentException("The buffer is smaller than one PASSTHRU_MSG.", nameof(destination));
        }

        if (message.Data.Length > MaxData)
        {
            throw new ArgumentException("The message data is longer than 4128 bytes.", nameof(message));
        }

        destination[..StructSize].Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0, 4), message.ProtocolId);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4, 4), message.RxStatus);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(8, 4), message.TxFlags);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(16, 4), (uint)message.Data.Length);
        message.Data.CopyTo(destination[HeaderSize..]);
    }

    /// <summary>False when the buffer is too short for the data size it announces, or the size is impossible.</summary>
    public static bool TryRead(ReadOnlySpan<byte> source, [NotNullWhen(true)] out J2534Message? message)
    {
        message = null;
        if (source.Length < HeaderSize)
        {
            return false;
        }

        var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(16, 4));
        if (dataSize > MaxData || source.Length < HeaderSize + (int)dataSize)
        {
            return false;
        }

        message = new J2534Message(
            BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(0, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(4, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(8, 4)),
            source.Slice(HeaderSize, (int)dataSize).ToArray());
        return true;
    }
}

/// <summary>CAN frames as J2534 messages: the data field is the identifier (4 bytes, high byte first) and the payload.</summary>
public static class J2534CanFrames
{
    public static J2534Message ToMessage(CanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Data.Length > 8)
        {
            throw new ArgumentException("A classical CAN frame holds at most 8 data bytes.", nameof(frame));
        }

        if (frame.Id > (frame.IsExtended ? 0x1FFFFFFFu : 0x7FFu))
        {
            throw new ArgumentException("The CAN identifier is out of range.", nameof(frame));
        }

        var data = new byte[4 + frame.Data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(data, frame.Id);
        frame.Data.CopyTo(data, 4);
        return new J2534Message(
            J2534Constants.ProtocolCan, 0, frame.IsExtended ? J2534Constants.TxCan29BitId : 0, data);
    }

    /// <summary>
    /// False for anything that is not a received CAN data frame: another protocol, a copy of a transmitted
    /// frame, a data field shorter than an identifier or longer than identifier plus 8 bytes.
    /// </summary>
    public static bool TryFromMessage(J2534Message message, [NotNullWhen(true)] out CanFrame? frame)
    {
        ArgumentNullException.ThrowIfNull(message);
        frame = null;
        if (message.ProtocolId != J2534Constants.ProtocolCan
            || (message.RxStatus & J2534Constants.RxTxMsgType) != 0
            || message.Data.Length is < 4 or > 12)
        {
            return false;
        }

        var extended = (message.RxStatus & J2534Constants.RxCan29BitId) != 0;
        var id = BinaryPrimitives.ReadUInt32BigEndian(message.Data);
        if (id > (extended ? 0x1FFFFFFFu : 0x7FFu))
        {
            return false;
        }

        frame = new CanFrame(id, extended, message.Data[4..]);
        return true;
    }
}
