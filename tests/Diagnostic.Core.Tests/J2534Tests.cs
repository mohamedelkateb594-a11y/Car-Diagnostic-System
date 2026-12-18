using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using Adapters.Mock;
using Adapters.Vci;
using Adapters.Vci.J2534;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: a fake J2534 driver (no DLL, no device) wired to a simulated CAN ECU. These tests check this
/// project's use of the J2534 functions, not the behaviour of any real driver or device.
/// </summary>
public class J2534Tests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(200);

    private static CancellationToken Within(int seconds) =>
        new CancellationTokenSource(TimeSpan.FromSeconds(seconds)).Token;

    // RPM only (PID 0C), raw 1A F8 = 1726; one stored code P0133.
    private static byte[]? Engine(byte[] request) => request switch
    {
        [0x01, 0x00] => [0x41, 0x00, 0x00, 0x10, 0x00, 0x00],
        [0x01, 0x0C] => [0x41, 0x0C, 0x1A, 0xF8],
        [0x03] => [0x43, 0x01, 0x01, 0x33],
        [0x07] => [0x47, 0x00],
        _ => null,
    };

    [Fact]
    public void The_message_structure_has_the_documented_size_and_round_trips()
    {
        var message = new J2534Message(5, 0x100, 0x40, [0, 0, 7, 0xE8, 1, 2, 3]);
        var buffer = new byte[J2534MessageCodec.StructSize];

        J2534MessageCodec.Write(message, buffer);

        Assert.Equal(4152, J2534MessageCodec.StructSize);
        Assert.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(0, 4)));
        Assert.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(16, 4)));
        Assert.Equal(new byte[] { 0, 0, 7, 0xE8, 1, 2, 3 }, buffer[24..31]);
        Assert.True(J2534MessageCodec.TryRead(buffer, out var read));
        Assert.Equal(message.ProtocolId, read.ProtocolId);
        Assert.Equal(message.RxStatus, read.RxStatus);
        Assert.Equal(message.TxFlags, read.TxFlags);
        Assert.Equal(message.Data, read.Data);
    }

    [Fact]
    public void An_impossible_data_size_is_not_read_and_too_long_data_is_not_written()
    {
        var buffer = new byte[J2534MessageCodec.StructSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), 4129);

        Assert.False(J2534MessageCodec.TryRead(buffer, out _));
        Assert.False(J2534MessageCodec.TryRead(new byte[23], out _));
        Assert.Throws<ArgumentException>(
            () => J2534MessageCodec.Write(new J2534Message(5, 0, 0, new byte[4129]), buffer));
    }

    [Fact]
    public void A_can_frame_becomes_an_identifier_high_byte_first_plus_payload()
    {
        var standard = J2534CanFrames.ToMessage(new CanFrame(0x7E0, false, [2, 1, 0]));
        var extended = J2534CanFrames.ToMessage(new CanFrame(0x18DA10F1, true, [2, 1, 0]));

        Assert.Equal(5u, standard.ProtocolId);
        Assert.Equal(0u, standard.TxFlags);
        Assert.Equal(new byte[] { 0, 0, 7, 0xE0, 2, 1, 0 }, standard.Data);
        Assert.Equal(0x100u, extended.TxFlags);
        Assert.Equal(new byte[] { 0x18, 0xDA, 0x10, 0xF1, 2, 1, 0 }, extended.Data);
        Assert.Throws<ArgumentException>(() => J2534CanFrames.ToMessage(new CanFrame(0x800, false, [])));
        Assert.Throws<ArgumentException>(() => J2534CanFrames.ToMessage(new CanFrame(0x7E0, false, new byte[9])));
    }

    [Fact]
    public void A_received_message_becomes_a_frame_with_its_identifier_size()
    {
        Assert.True(J2534CanFrames.TryFromMessage(
            new J2534Message(5, 0, 0, [0, 0, 7, 0xE8, 3, 0x41, 0]), out var standard));
        Assert.True(J2534CanFrames.TryFromMessage(
            new J2534Message(5, 0x100, 0, [0x18, 0xDA, 0xF1, 0x10, 1]), out var extended));

        Assert.Equal((0x7E8u, false), (standard.Id, standard.IsExtended));
        Assert.Equal(new byte[] { 3, 0x41, 0 }, standard.Data);
        Assert.Equal((0x18DAF110u, true), (extended.Id, extended.IsExtended));
    }

    [Theory]
    [InlineData(5u, 1u, 7)] // copy of a transmitted frame
    [InlineData(6u, 0u, 7)] // another protocol
    [InlineData(5u, 0u, 3)] // no room for an identifier and data
    [InlineData(5u, 0u, 13)] // more than identifier + 8 bytes
    public void Messages_that_are_not_received_can_data_frames_are_ignored(uint protocol, uint rxStatus, int length)
    {
        var message = new J2534Message(protocol, rxStatus, 0, new byte[length]);

        Assert.False(J2534CanFrames.TryFromMessage(message, out _));
    }

    [Fact]
    public void An_identifier_that_does_not_fit_its_size_is_ignored()
    {
        var message = new J2534Message(5, 0, 0, [0, 0, 8, 0, 1]);

        Assert.False(J2534CanFrames.TryFromMessage(message, out _));
    }

    [Fact]
    public async Task Opening_connects_raw_can_for_both_id_sizes_and_installs_a_filter_for_each()
    {
        var api = new FakeJ2534Api();

        await using var channel = new J2534CanChannel(api);

        Assert.True(channel.Supports29BitIds);
        Assert.Equal(
            new[] { "Open", "Connect:5:800:500000", "Filter:0", "Filter:100", "ClearRx" },
            api.Calls.ToArray());
    }

    [Fact]
    public async Task A_driver_that_refuses_both_id_sizes_is_used_for_11_bit_only()
    {
        var api = new FakeJ2534Api { ConnectStatus = flags => flags != 0 ? J2534Status.InvalidFlags : J2534Status.NoError };

        await using var channel = new J2534CanChannel(api, new J2534Options { BaudRate = 250_000 });

        Assert.False(channel.Supports29BitIds);
        Assert.Equal(
            new[] { "Open", "Connect:5:800:250000", "Connect:5:0:250000", "Filter:0", "ClearRx" },
            api.Calls.ToArray());
    }

    [Fact]
    public void A_failing_open_reports_the_driver_status_and_releases_the_driver()
    {
        var api = new FakeJ2534Api { OpenStatus = J2534Status.DeviceInUse };

        var error = Assert.Throws<J2534Exception>(() => new J2534CanChannel(api));

        Assert.Equal(J2534Status.DeviceInUse, error.Status);
        Assert.Equal("PassThruOpen", error.Function);
        Assert.Contains("DeviceInUse", error.Message);
        Assert.Contains("fake driver text", error.Message);
        Assert.Equal(new[] { "Open", "Dispose" }, api.Calls.ToArray());
    }

    [Fact]
    public async Task A_failing_connect_closes_the_device_it_opened()
    {
        var api = new FakeJ2534Api { ConnectStatus = _ => J2534Status.InvalidBaudrate };

        var error = await Assert.ThrowsAsync<J2534Exception>(() =>
        {
            _ = new J2534CanChannel(api);
            return Task.CompletedTask;
        });

        Assert.Equal(J2534Status.InvalidBaudrate, error.Status);
        Assert.Equal(new[] { "Open", "Connect:5:800:500000", "Close", "Dispose" }, api.Calls.ToArray());
    }

    [Fact]
    public async Task Frames_are_written_and_read_and_copies_of_sent_frames_are_skipped()
    {
        var api = new FakeJ2534Api();
        await using var channel = new J2534CanChannel(api);
        api.Inject(new J2534Message(5, 0x1, 0, [0, 0, 7, 0xE0, 2, 1, 0]));
        api.Inject(new J2534Message(5, 0, 0, [0, 0, 7, 0xE8, 3, 0x41, 0]));

        await channel.SendAsync(new CanFrame(0x7E0, false, [2, 1, 0]), None);
        await channel.SendAsync(new CanFrame(0x18DA10F1, true, [2, 1, 0]), None);
        var frame = await channel.ReceiveAsync(Within(2));

        Assert.Equal((0x7E8u, false), (frame.Id, frame.IsExtended));
        Assert.Equal(new byte[] { 3, 0x41, 0 }, frame.Data);
        Assert.Equal(2, api.Written.Count);
        Assert.Equal(new byte[] { 0, 0, 7, 0xE0, 2, 1, 0 }, api.Written[0].Data);
        Assert.Equal(0x100u, api.Written[1].TxFlags);
    }

    [Fact]
    public async Task Discard_clears_the_device_buffer_and_the_queue()
    {
        var api = new FakeJ2534Api();
        await using var channel = new J2534CanChannel(api);
        api.Inject(new J2534Message(5, 0, 0, [0, 0, 7, 0xE8, 1, 0xAA]));
        Assert.Equal(0x7E8u, (await channel.ReceiveAsync(Within(2))).Id);
        api.Inject(new J2534Message(5, 0, 0, [0, 0, 7, 0xE9, 1, 0xBB]));
        await Task.Delay(50);

        await channel.DiscardReceivedAsync(None);
        api.Inject(new J2534Message(5, 0, 0, [0, 0, 7, 0xEA, 1, 0xCC]));

        Assert.Equal(0x7EAu, (await channel.ReceiveAsync(Within(2))).Id);
        Assert.Equal(2, api.Calls.Count(c => c == "ClearRx"));
    }

    [Fact]
    public async Task A_lost_device_ends_the_link_and_fails_receive_and_send()
    {
        var api = new FakeJ2534Api();
        await using var channel = new J2534CanChannel(api);
        Assert.True(channel.IsLinkUp);

        api.ReadStatus = J2534Status.DeviceNotConnected;

        var failure = await Assert.ThrowsAsync<IOException>(() => channel.ReceiveAsync(Within(2)));
        var send = await Assert.ThrowsAsync<IOException>(() => channel.SendAsync(new CanFrame(0x7E0, false, [2, 1, 0]), None));
        Assert.Contains("DeviceNotConnected", failure.Message);
        Assert.False(channel.IsLinkUp);
        Assert.NotNull(send);
    }

    [Fact]
    public async Task A_write_that_the_driver_rejects_is_reported_with_its_status()
    {
        var api = new FakeJ2534Api { WriteStatus = J2534Status.BufferFull };
        await using var channel = new J2534CanChannel(api);

        var error = await Assert.ThrowsAsync<J2534Exception>(
            () => channel.SendAsync(new CanFrame(0x7E0, false, [2, 1, 0]), None));

        Assert.Equal(J2534Status.BufferFull, error.Status);
        Assert.True(channel.IsLinkUp);
    }

    [Fact]
    public async Task Dispose_disconnects_then_closes_then_releases_the_driver_once()
    {
        var api = new FakeJ2534Api();
        var channel = new J2534CanChannel(api);

        await channel.DisposeAsync();
        await channel.DisposeAsync();

        Assert.Equal(new[] { "Disconnect", "Close", "Dispose" }, api.Calls.TakeLast(3).ToArray());
        Assert.Single(api.Calls, c => c == "Dispose");
    }

    [Fact]
    public async Task A_cancelled_receive_ends_quickly_and_takes_no_later_frame()
    {
        var api = new FakeJ2534Api();
        await using var channel = new J2534CanChannel(api);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => channel.ReceiveAsync(cts.Token));

        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(500), $"took {watch.Elapsed}");
        api.Inject(new J2534Message(5, 0, 0, [0, 0, 7, 0xE8, 1, 0x55]));
        Assert.Equal(new byte[] { 1, 0x55 }, (await channel.ReceiveAsync(Within(2))).Data);
    }

    [Fact]
    public void The_provider_lists_registered_drivers_with_unique_ids_and_honest_labels()
    {
        var catalog = new FakeCatalog(
            new J2534DeviceEntry("Acme", "Link 1", @"C:\a.dll"),
            new J2534DeviceEntry("Acme", "Link 1", @"C:\b.dll"),
            new J2534DeviceEntry(string.Empty, "Solo", @"C:\c.dll"));

        var real = new J2534Provider(catalog).Enumerate();
        var simulated = new J2534Provider(catalog, simulated: true).Enumerate();

        Assert.Equal(
            new[] { "j2534:acme-link-1", "j2534:acme-link-1-2", "j2534:solo" },
            real.Select(s => s.Id).ToArray());
        Assert.All(real, s => Assert.False(s.IsSimulated));
        Assert.All(real, s => Assert.Contains("not verified on hardware", s.DisplayName));
        Assert.All(real, s => Assert.DoesNotContain("SIMULATED", s.DisplayName));
        Assert.All(simulated, s => Assert.True(s.IsSimulated));
        Assert.All(simulated, s => Assert.StartsWith("SIMULATED", s.DisplayName, StringComparison.Ordinal));
    }

    [Fact]
    public void A_catalog_that_cannot_be_read_gives_no_devices_and_other_systems_have_none()
    {
        Assert.Empty(new J2534Provider(new FakeCatalog(new IOException("registry"))).Enumerate());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Empty(new J2534Provider().Enumerate());
            Assert.Throws<PlatformNotSupportedException>(() => J2534DllApi.Load("driver.dll"));
        }
    }

    [Fact]
    public void The_default_providers_include_socketcan_j2534_and_slcan()
    {
        var names = DefaultCanProviders.Create().Select(p => p.Name).ToArray();

        Assert.Equal(new[] { "SocketCAN", "J2534", "SLCAN" }, names);
    }

    [Theory]
    [InlineData(0x7E0u, 0x7E8u, "can:7E8")]
    [InlineData(0x18DA10F1u, 0x18DAF110u, "can:18DAF110")]
    public async Task The_core_scans_and_reads_an_ecu_through_a_j2534_device(uint request, uint response, string ecuId)
    {
        var api = new FakeJ2534Api(new SimulatedCanEcu(request, response, Engine));
        var provider = new J2534Provider(
            new FakeCatalog(new J2534DeviceEntry("Acme", "Link", @"C:\acme.dll")), _ => api, simulated: true);
        var adapterId = Assert.Single(provider.Enumerate()).Id;
        await using var manager = new VciConnectionManager(
            new AutoCanVciAdapter([provider], Window),
            new DiagnosticOptions { EcuDiscoveryWindow = Window });
        var service = new DiagnosticService(manager);

        var session = await service.StartSessionAsync(adapterId, null, None);
        Assert.NotNull(session.Data);
        var scan = await service.FullScanAsync(session.Data.SessionId, None);
        var live = await service.ReadLiveDataAsync(session.Data.SessionId, ecuId, [], None);

        Assert.Equal(OperationStatus.Success, session.Status);
        Assert.True(session.Data.IsSimulated);
        Assert.NotNull(scan.Data);
        var ecu = Assert.Single(scan.Data);
        Assert.Equal(ecuId, ecu.EcuId);
        Assert.Equal("P0133", Assert.Single(ecu.Dtcs).Code);
        Assert.Equal(OperationStatus.Success, live.Status);
        Assert.Equal(1726, Assert.Single(live.Data!).Value);
        Assert.Contains("Connect:5:800:500000", api.Calls);
    }

    [Fact]
    public async Task A_driver_that_cannot_be_opened_is_a_channel_open_failure_in_the_core()
    {
        var api = new FakeJ2534Api { OpenStatus = J2534Status.DeviceNotConnected };
        var provider = new J2534Provider(
            new FakeCatalog(new J2534DeviceEntry("Acme", "Link", @"C:\acme.dll")), _ => api);
        var adapter = new AutoCanVciAdapter([provider], Window);

        var result = await adapter.ConnectAsync(Assert.Single(provider.Enumerate()).Id, None);

        Assert.Equal(OperationStatus.TransportError, result.Status);
        Assert.Equal("ChannelOpenFailed", result.ErrorCode);
        Assert.Contains("DeviceNotConnected", result.Message);
        Assert.False(adapter.IsConnected);
    }

    private sealed class FakeCatalog : IJ2534DeviceCatalog
    {
        private readonly J2534DeviceEntry[] _entries;
        private readonly Exception? _failure;

        public FakeCatalog(params J2534DeviceEntry[] entries) => _entries = entries;

        public FakeCatalog(Exception failure)
        {
            _entries = [];
            _failure = failure;
        }

        public IReadOnlyList<J2534DeviceEntry> List() => _failure is null ? _entries : throw _failure;
    }

    /// <summary>A J2534 driver that moves frames to and from a simulated bus and records every call.</summary>
    private sealed class FakeJ2534Api(ICanChannel? bus = null) : IJ2534Api
    {
        private readonly ConcurrentQueue<J2534Message> _received = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<string> _calls = new();
        private readonly ConcurrentQueue<J2534Message> _written = new();

        public IReadOnlyCollection<string> Calls => _calls;

        public IReadOnlyList<J2534Message> Written => _written.ToArray();

        public int OpenStatus { get; set; }

        public Func<uint, int>? ConnectStatus { get; set; }

        public volatile int ReadStatus;

        public int WriteStatus { get; set; }

        public void Inject(J2534Message message) => _received.Enqueue(message);

        public int Open(out uint deviceId)
        {
            _calls.Enqueue("Open");
            deviceId = 1;
            return OpenStatus;
        }

        public int Close(uint deviceId)
        {
            _calls.Enqueue("Close");
            return 0;
        }

        public int Connect(uint deviceId, uint protocolId, uint flags, uint baudRate, out uint channelId)
        {
            _calls.Enqueue($"Connect:{protocolId}:{flags:X}:{baudRate}");
            channelId = 7;
            var status = ConnectStatus?.Invoke(flags) ?? 0;
            if (status == 0 && bus is not null)
            {
                _ = Task.Run(PumpAsync);
            }

            return status;
        }

        public int Disconnect(uint channelId)
        {
            _calls.Enqueue("Disconnect");
            return 0;
        }

        public int ReadMsgs(
            uint channelId, uint protocolId, int maxMessages, uint timeoutMs, List<J2534Message> received)
        {
            if (ReadStatus != 0)
            {
                return ReadStatus;
            }

            while (received.Count < maxMessages && _received.TryDequeue(out var message))
            {
                received.Add(message);
            }

            return received.Count > 0 ? J2534Status.NoError : J2534Status.BufferEmpty;
        }

        public int WriteMsg(uint channelId, J2534Message message, uint timeoutMs)
        {
            if (WriteStatus != 0)
            {
                return WriteStatus;
            }

            _written.Enqueue(message);
            if (bus is not null)
            {
                var id = BinaryPrimitives.ReadUInt32BigEndian(message.Data);
                var extended = (message.TxFlags & J2534Constants.TxCan29BitId) != 0;
                bus.SendAsync(new CanFrame(id, extended, message.Data[4..]), CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
            }

            return J2534Status.NoError;
        }

        public int StartPassAllFilter(uint channelId, uint protocolId, uint txFlags, out uint filterId)
        {
            _calls.Enqueue($"Filter:{txFlags:X}");
            filterId = 1;
            return 0;
        }

        public int ClearRxBuffer(uint channelId)
        {
            _calls.Enqueue("ClearRx");
            return 0;
        }

        public string GetLastError() => "fake driver text";

        public void Dispose()
        {
            _calls.Enqueue("Dispose");
            _stop.Cancel();
        }

        private async Task PumpAsync()
        {
            try
            {
                while (true)
                {
                    var frame = await bus!.ReceiveAsync(_stop.Token);
                    var data = J2534CanFrames.ToMessage(frame).Data;
                    _received.Enqueue(new J2534Message(
                        J2534Constants.ProtocolCan, frame.IsExtended ? J2534Constants.RxCan29BitId : 0, 0, data));
                }
            }
            catch (OperationCanceledException)
            {
                // The driver was released.
            }
        }
    }
}
