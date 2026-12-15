using System.Text;
using System.Threading.Channels;
using Adapters.IsoTp;
using Adapters.Slcan;
using Contracts;
using Diagnostic.Cli;
using Diagnostic.Core;
using Diagnostic.Protocols;

namespace Adapters.Slcan.Tests;

/// <summary>TEST DATA: a simulated SLCAN adapter with two simulated ECUs.</summary>
public class SlcanTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Theory]
    [InlineData(0x7DFu, false, "t7DF3020100\r")]
    [InlineData(0x18DB33F1u, true, "T18DB33F13020100\r")]
    public void Frames_are_encoded_and_decoded(uint id, bool extended, string text)
    {
        Assert.Equal(text, SlcanCodec.Encode(new CanFrame(id, extended, [0x02, 0x01, 0x00])));

        Assert.True(SlcanCodec.TryDecode(text.TrimEnd('\r'), out var frame));
        Assert.Equal(id, frame.Id);
        Assert.Equal(extended, frame.IsExtended);
        Assert.Equal(new byte[] { 0x02, 0x01, 0x00 }, frame.Data);
    }

    [Theory]
    [InlineData("")]
    [InlineData("z")]
    [InlineData("t7E89")]
    [InlineData("t7E8201")]
    [InlineData("t8001FF")]
    [InlineData("t7E81GG")]
    public void Other_lines_are_not_frames(string line) => Assert.False(SlcanCodec.TryDecode(line, out _));

    [Fact]
    public async Task Two_ecus_are_scanned_through_the_serial_protocol_with_a_multi_frame_vin()
    {
        var device = new FakeAdapter();
        await using var manager = new VciConnectionManager(
            new IsoTpVciAdapter(
                new AdapterInfo("slcan", "SIMULATED SLCAN", "Test", "Test", "0", []),
                () => SlcanCanChannel.Open(device, SlcanBitrate.Kbps500),
                new IsoTpOptions(0x7E0, 0x7E8, false),
                true),
            new DiagnosticOptions { EcuDiscoveryWindow = TimeSpan.FromMilliseconds(300) });
        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync("slcan", null, None);
        Assert.NotNull(session.Data);

        var vin = await service.ReadVehicleIdentityAsync(session.Data.SessionId, None);
        var scan = await service.FullScanAsync(session.Data.SessionId, None);

        Assert.Equal("TESTVIN0123456789", vin.Data?.Vin);
        Assert.Equal(OperationStatus.Success, scan.Status);
        Assert.NotNull(scan.Data);
        Assert.Equal(new[] { "can:7E8", "can:7E9" }, scan.Data.Select(e => e.EcuId));
        Assert.Equal("P0700", Assert.Single(scan.Data[1].Dtcs).Code);
        Assert.Equal(new[] { "C", "S6", "O" }, device.Commands.Take(3));
    }

    [Fact]
    public void A_rejected_open_command_fails_the_open() =>
        Assert.Throws<IOException>(
            () => SlcanCanChannel.Open(new FakeAdapter { RejectOpen = true }, SlcanBitrate.Kbps500));

    [Fact]
    public async Task Cancelled_receive_does_not_take_a_later_frame()
    {
        var device = new FakeAdapter();
        await using var channel = SlcanCanChannel.Open(device, SlcanBitrate.Kbps250);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => channel.ReceiveAsync(cancel.Token));
        device.Emit("t7E8100\r");
        var frame = await channel.ReceiveAsync(None);

        Assert.Equal(0x7E8u, frame.Id);
    }

    [Fact]
    public async Task Cli_runs_against_the_simulated_vehicle()
    {
        var output = new StringWriter();

        var exit = await CliRunner.RunAsync(["--simulate"], output, None);

        Assert.Equal(0, exit);
        Assert.Contains("== ECU can:7E8", output.ToString(), StringComparison.Ordinal);
    }

    private sealed class FakeAdapter : Stream
    {
        private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>();
        private byte[]? _vinRest;

        public bool RejectOpen { get; init; }

        public List<string> Commands { get; } = [];

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Emit(string text) => _output.Writer.TryWrite(Encoding.ASCII.GetBytes(text));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var next = await _output.Reader.ReadAsync(cancellationToken);
            next.CopyTo(buffer);
            return next.Length;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Handle(Encoding.ASCII.GetString(buffer.Span).TrimEnd('\r'));
            return ValueTask.CompletedTask;
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            Handle(Encoding.ASCII.GetString(buffer, offset, count).TrimEnd('\r'));

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        private void Handle(string line)
        {
            Commands.Add(line);
            if (line == "O" && RejectOpen)
            {
                Emit("\a");
            }

            if (!SlcanCodec.TryDecode(line, out var frame))
            {
                return;
            }

            // Flow control for the VIN: send the two consecutive frames.
            if (frame.Data[0] == 0x30 && _vinRest is { } rest)
            {
                _vinRest = null;
                Send(0x7E8, [0x21, .. rest[..7]]);
                Send(0x7E8, [0x22, .. rest[7..]]);
                return;
            }

            var request = Convert.ToHexString(frame.Data[1..(1 + (frame.Data[0] & 0x0F))]);
            if (frame.Id == 0x7DF)
            {
                Send(0x7E8, [0x06, 0x41, 0x00, 0x00, 0x00, 0x00, 0x00]);
                Send(0x7E9, [0x06, 0x41, 0x00, 0x00, 0x00, 0x00, 0x00]);
                return;
            }

            var ecu = frame.Id + 8;
            switch (request)
            {
                case "0902":
                    byte[] payload = [0x49, 0x02, 0x01, .. "TESTVIN0123456789"u8];
                    _vinRest = payload[6..];
                    Send(ecu, [0x10, (byte)payload.Length, .. payload[..6]]);
                    break;
                case "03":
                    Send(ecu, ecu == 0x7E8 ? [0x04, 0x43, 0x01, 0x01, 0x33] : [0x04, 0x43, 0x01, 0x07, 0x00]);
                    break;
                case "07":
                    Send(ecu, [0x02, 0x47, 0x00]);
                    break;
            }
        }

        private void Send(uint id, byte[] data) => Emit(SlcanCodec.Encode(new CanFrame(id, false, data)));
    }
}
