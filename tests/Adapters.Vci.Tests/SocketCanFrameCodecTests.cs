using Adapters.Vci.SocketCan;
using Diagnostic.Protocols;

namespace Adapters.Vci.Tests;

public class SocketCanFrameCodecTests
{
    [Fact]
    public void A_standard_frame_has_the_kernel_layout_and_round_trips()
    {
        var encoded = SocketCanFrameCodec.Encode(new CanFrame(0x7E0, false, [0x02, 0x01, 0x00]));

        Assert.Equal(16, encoded.Length);
        Assert.Equal(0x7E0u, BitConverter.ToUInt32(encoded, 0));
        Assert.Equal(3, encoded[4]);
        Assert.Equal(new byte[] { 0x02, 0x01, 0x00 }, encoded[8..11]);
        Assert.True(SocketCanFrameCodec.TryDecode(encoded, out var frame));
        Assert.Equal(0x7E0u, frame.Id);
        Assert.False(frame.IsExtended);
        Assert.Equal(new byte[] { 0x02, 0x01, 0x00 }, frame.Data);
    }

    [Fact]
    public void An_extended_frame_sets_the_extended_flag_and_round_trips()
    {
        var encoded = SocketCanFrameCodec.Encode(new CanFrame(0x18DAF110, true, [1, 2, 3, 4, 5, 6, 7, 8]));

        Assert.Equal(0x18DAF110u | SocketCanFrameCodec.ExtendedFlag, BitConverter.ToUInt32(encoded, 0));
        Assert.True(SocketCanFrameCodec.TryDecode(encoded, out var frame));
        Assert.Equal(0x18DAF110u, frame.Id);
        Assert.True(frame.IsExtended);
        Assert.Equal(8, frame.Data.Length);
    }

    [Fact]
    public void Frames_that_cannot_exist_are_refused()
    {
        Assert.Throws<ArgumentException>(() => SocketCanFrameCodec.Encode(new CanFrame(0x7E0, false, new byte[9])));
        Assert.Throws<ArgumentOutOfRangeException>(() => SocketCanFrameCodec.Encode(new CanFrame(0x800, false, [])));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SocketCanFrameCodec.Encode(new CanFrame(0x20000000, true, [])));
    }

    [Theory]
    [InlineData(0x40000000u, 0)] // remote transmission request
    [InlineData(0x20000000u, 0)] // error frame
    [InlineData(0x123u, 9)] // impossible length
    public void Only_data_frames_are_decoded(uint rawId, int length)
    {
        var buffer = new byte[16];
        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), rawId);
        buffer[4] = (byte)length;

        Assert.False(SocketCanFrameCodec.TryDecode(buffer, out _));
    }

    [Fact]
    public void A_short_buffer_is_not_a_frame()
    {
        Assert.False(SocketCanFrameCodec.TryDecode(new byte[15], out _));
    }
}
