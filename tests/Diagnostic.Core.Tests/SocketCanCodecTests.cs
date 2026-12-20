using Adapters.Vci;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

public class SocketCanCodecTests
{
    [Theory]
    [InlineData(0x7DFu, false)]
    [InlineData(0x18DB33F1u, true)]
    public void A_frame_survives_the_kernel_layout(uint id, bool extended)
    {
        var raw = SocketCanFrameCodec.Encode(new CanFrame(id, extended, [0x02, 0x01, 0x00]));

        Assert.Equal(SocketCanFrameCodec.FrameSize, raw.Length);
        Assert.Equal(3, raw[4]);
        Assert.True(SocketCanFrameCodec.TryDecode(raw, out var frame));
        Assert.Equal(id, frame.Id);
        Assert.Equal(extended, frame.IsExtended);
        Assert.Equal(new byte[] { 0x02, 0x01, 0x00 }, frame.Data);
    }

    [Fact]
    public void The_extended_flag_is_the_top_bit_of_the_identifier()
    {
        var raw = SocketCanFrameCodec.Encode(new CanFrame(0x18DAF110, true, []));

        Assert.Equal(0x98DAF110u, BitConverter.ToUInt32(raw, 0));
    }

    [Fact]
    public void Remote_error_and_short_frames_are_not_data_frames()
    {
        var remote = new byte[16];
        BitConverter.TryWriteBytes(remote.AsSpan(0, 4), 0x40000123u);
        var error = new byte[16];
        BitConverter.TryWriteBytes(error.AsSpan(0, 4), 0x20000001u);
        var tooLong = new byte[16];
        tooLong[4] = 9;

        Assert.False(SocketCanFrameCodec.TryDecode(remote, out _));
        Assert.False(SocketCanFrameCodec.TryDecode(error, out _));
        Assert.False(SocketCanFrameCodec.TryDecode(tooLong, out _));
        Assert.False(SocketCanFrameCodec.TryDecode(new byte[8], out _));
    }

    [Fact]
    public void An_identifier_that_does_not_fit_is_refused()
    {
        Assert.Throws<ArgumentException>(() => SocketCanFrameCodec.Encode(new CanFrame(0x800, false, [])));
    }

    [Fact]
    public void Only_can_interfaces_are_listed_and_virtual_ones_say_simulated()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var (name, type) in new[] { ("can0", "280"), ("eth0", "1"), ("vcan0", "280") })
            {
                Directory.CreateDirectory(Path.Combine(root.FullName, name));
                File.WriteAllText(Path.Combine(root.FullName, name, "type"), type + "\n");
            }

            var sources = new SocketCanProvider(root.FullName).Enumerate();

            Assert.Equal(new[] { "socketcan:can0", "socketcan:vcan0" }, sources.Select(s => s.Id));
            Assert.False(sources[0].IsSimulated);
            Assert.True(sources[1].IsSimulated);
            Assert.Contains("SIMULATED", sources[1].DisplayName, StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(true);
        }
    }
}
