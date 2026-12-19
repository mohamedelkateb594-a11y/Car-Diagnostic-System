using System.Text;
using System.Threading.Channels;
using Adapters.Mock;
using Adapters.Slcan;
using Adapters.Vci;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: SLCAN over a fake serial device that speaks the SLCAN text protocol and carries a simulated ECU,
/// through the real SlcanProvider, SlcanCanChannel, AutoCanVciAdapter, the supervisor and DiagnosticService.
/// No real adapter or vehicle is involved.
/// </summary>
public class SlcanIntegrationTests
{
    private const string UsbPort = "/dev/ttyUSB0";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(150);

    private static readonly DiagnosticOptions Options = new()
    {
        EcuDiscoveryWindow = Window,
        RequestTimeout = TimeSpan.FromMilliseconds(500),
    };

    private static readonly ReconnectPolicy Fast = new()
    {
        MaxAttempts = 5,
        InitialDelay = TimeSpan.FromMilliseconds(10),
        MaxDelay = TimeSpan.FromMilliseconds(40),
        CheckInterval = TimeSpan.FromMilliseconds(20),
    };

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for: " + what);
            await Task.Delay(20);
        }
    }

    private sealed class Rig
    {
        private readonly object _gate = new();
        private readonly List<FakeSlcanDevice> _opened = [];

        public SlcanProvider Provider => new(
            () => ["/dev/ttyS0", "/dev/ttyS1", UsbPort],
            SlcanBitrate.Kbps500,
            (_, rate) =>
            {
                var device = new FakeSlcanDevice();
                lock (_gate)
                {
                    _opened.Add(device);
                }

                return SlcanCanChannel.Open(device, rate);
            });

        public int OpenCount
        {
            get
            {
                lock (_gate)
                {
                    return _opened.Count;
                }
            }
        }

        public FakeSlcanDevice Latest
        {
            get
            {
                lock (_gate)
                {
                    return _opened[^1];
                }
            }
        }
    }

    [Fact]
    public async Task Only_the_usb_serial_port_is_listed_and_it_is_labelled_not_verified()
    {
        var rig = new Rig();
        var adapter = new AutoCanVciAdapter([rig.Provider], Window);

        var found = await adapter.DiscoverAsync(None);

        var device = Assert.Single(found);
        Assert.Equal("slcan:" + UsbPort, device.AdapterId);
        Assert.Contains("not verified on hardware", device.DisplayName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vin_scan_dtcs_and_live_data_are_read_through_the_slcan_channel()
    {
        var rig = new Rig();
        await using var manager = new VciConnectionManager(new AutoCanVciAdapter([rig.Provider], Window), Options);
        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync("slcan:" + UsbPort, null, None);
        Assert.NotNull(session.Data);
        var id = session.Data.SessionId;

        var vin = await service.ReadVehicleIdentityAsync(id, None);
        var scan = await service.FullScanAsync(id, None);
        var live = await service.ReadLiveDataAsync(id, "can:7E8", [], None);

        Assert.Equal("SLCANTEST12345678", vin.Data?.Vin);
        Assert.NotNull(scan.Data);
        var ecu = Assert.Single(scan.Data);
        Assert.Equal("can:7E8", ecu.EcuId);
        Assert.Equal("P0133", Assert.Single(ecu.Dtcs).Code);
        Assert.NotNull(live.Data);
        var rpm = Assert.Single(live.Data, p => p.Unit == "rpm");
        Assert.InRange(rpm.Value, 999, 1001);
        Assert.True(rig.OpenCount >= 1);
    }

    [Fact]
    public async Task A_pulled_adapter_is_noticed_and_the_next_one_is_connected_and_works()
    {
        var rig = new Rig();
        var log = new ConnectionLog();
        await using var manager = new VciConnectionManager(
            new LoggingVciAdapter(new AutoCanVciAdapter([rig.Provider], Window), log), Options);
        await using var supervisor = new VciSupervisor(manager, log, Fast);
        var adapter = new SupervisedVciAdapter(manager, supervisor);
        var service = new DiagnosticService(manager);
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        supervisor.Reconnected += (_, _) => reconnected.TrySetResult();

        var connected = await adapter.ConnectAsync("slcan:" + UsbPort, None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        var opensBefore = rig.OpenCount;
        rig.Latest.Unplug();
        await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(VciConnectionState.Connected, supervisor.State);
        Assert.True(rig.OpenCount > opensBefore);
        var events = log.Snapshot().Select(e => e.Event).ToList();
        Assert.Contains("ConnectionLost", events);
        Assert.Contains("Reconnected", events);
        var session = await service.StartSessionAsync("slcan:" + UsbPort, null, None);
        Assert.NotNull(session.Data);
        var dtcs = await service.ReadDtcsAsync(session.Data.SessionId, "can:7E8", None);
        Assert.Equal(OperationStatus.Success, dtcs.Status);
        Assert.Equal("P0133", Assert.Single(dtcs.Data!).Code);
    }

    [Fact]
    public async Task While_the_adapter_is_gone_reads_fail_cleanly()
    {
        var rig = new Rig();
        await using var manager = new VciConnectionManager(new AutoCanVciAdapter([rig.Provider], Window), Options);
        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync("slcan:" + UsbPort, null, None);
        Assert.NotNull(session.Data);

        rig.Latest.Unplug();
        await WaitUntilAsync(() => !manager.IsConnected, "the link loss to be noticed");
        var dtcs = await service.ReadDtcsAsync(session.Data.SessionId, "can:7E8", None);

        Assert.Equal(OperationStatus.NotConnected, dtcs.Status);
    }

    // Engine ECU: PIDs 04, 05, 0C, 0D, one stored code P0133, a VIN. All values are made up.
    private static byte[]? Respond(byte[] request) => request switch
    {
        [0x01, 0x00] => [0x41, 0x00, 0x18, 0x18, 0x00, 0x00],
        [0x01, 0x04] => [0x41, 0x04, 0x66],
        [0x01, 0x05] => [0x41, 0x05, 0x7D],
        [0x01, 0x0C] => [0x41, 0x0C, 0x0F, 0xA0],
        [0x01, 0x0D] => [0x41, 0x0D, 0x00],
        [0x03] => [0x43, 0x01, 0x01, 0x33],
        [0x07] => [0x47, 0x00],
        [0x09, 0x02] => [0x49, 0x02, 0x01, .. "SLCANTEST12345678"u8],
        _ => null,
    };

    /// <summary>A serial device that speaks SLCAN (text commands ending in CR) and has one simulated ECU behind it.</summary>
    private sealed class FakeSlcanDevice : Stream
    {
        private readonly SimulatedCanEcu _ecu = new(0x7E0, 0x7E8, Respond);
        private readonly Channel<byte[]> _toHost = Channel.CreateUnbounded<byte[]>();
        private readonly CancellationTokenSource _stop = new();
        private readonly StringBuilder _line = new();
        private byte[] _left = [];
        private volatile bool _unplugged;

        public FakeSlcanDevice() => _ = Task.Run(PumpAsync);

        public void Unplug()
        {
            _unplugged = true;
            _toHost.Writer.TryComplete();
        }

        public override bool CanRead => true;

        public override bool CanWrite => true;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_unplugged)
            {
                throw new IOException("The fake SLCAN device was unplugged.");
            }

            foreach (var b in buffer)
            {
                if (b != (byte)'\r')
                {
                    _line.Append((char)b);
                    continue;
                }

                var text = _line.ToString();
                _line.Clear();
                if (text.Length > 0 && (text[0] == 't' || text[0] == 'T'))
                {
                    if (SlcanCodec.TryDecode(text, out var frame))
                    {
                        _ecu.SendAsync(frame, CancellationToken.None).GetAwaiter().GetResult();
                    }
                }
                else
                {
                    _toHost.Writer.TryWrite([(byte)'\r']);
                }
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_left.Length == 0)
            {
                try
                {
                    _left = await _toHost.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (ChannelClosedException)
                {
                    return 0;
                }
            }

            var count = Math.Min(buffer.Length, _left.Length);
            _left.AsMemory(0, count).CopyTo(buffer);
            _left = _left[count..];
            return count;
        }

        protected override void Dispose(bool disposing)
        {
            _stop.Cancel();
            _toHost.Writer.TryComplete();
            base.Dispose(disposing);
        }

        private async Task PumpAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var frame = await _ecu.ReceiveAsync(_stop.Token).ConfigureAwait(false);
                    _toHost.Writer.TryWrite(Encoding.ASCII.GetBytes(SlcanCodec.Encode(frame)));
                }
            }
            catch (OperationCanceledException)
            {
                // The device was disposed.
            }
        }
    }
}
