using System.Threading.Channels;
using Adapters.IsoTp;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: several simulated ECUs on one simulated CAN bus.</summary>
public class MultiEcuTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly DiagnosticOptions Options = new()
    {
        EcuDiscoveryWindow = TimeSpan.FromMilliseconds(200),
        RequestTimeout = TimeSpan.FromMilliseconds(300),
    };

    // RPM only (PID 0C) with raw value 1A F8 = 1726.
    private static byte[]? Engine(byte[] request) => request switch
    {
        [0x01, 0x00] => [0x41, 0x00, 0x00, 0x10, 0x00, 0x00],
        [0x01, 0x0C] => [0x41, 0x0C, 0x1A, 0xF8],
        [0x03] => [0x43, 0x01, 0x01, 0x33],
        [0x07] => [0x47, 0x00],
        _ => null,
    };

    private static byte[]? Second(byte[] request) => request switch
    {
        [0x03] => [0x43, 0x01, 0x07, 0x00],
        [0x07] => [0x47, 0x00],
        _ => null,
    };

    private static byte[]? Silent(byte[] request) => null;

    [Fact]
    public async Task Full_scan_reads_each_ecu_and_a_silent_one_does_not_stop_it()
    {
        await using var manager = Manager((0x7E8, Engine), (0x7E9, Silent), (0x7EA, Second));
        var service = new DiagnosticService(manager);
        var session = await StartAsync(service);

        var scan = await service.FullScanAsync(session, None);

        Assert.Equal(OperationStatus.PartialSuccess, scan.Status);
        Assert.NotNull(scan.Data);
        Assert.Equal(new[] { "can:7E8", "can:7E9", "can:7EA" }, scan.Data.Select(e => e.EcuId));
        Assert.Equal(
            new[] { EcuScanStatus.Responded, EcuScanStatus.NoResponse, EcuScanStatus.Responded },
            scan.Data.Select(e => e.Status));
        var engine = Assert.Single(scan.Data[0].Dtcs);
        Assert.Equal("P0133", engine.Code);
        Assert.Equal("can:7E8", engine.EcuId);
        Assert.Equal("P0700", Assert.Single(scan.Data[2].Dtcs).Code);
    }

    [Fact]
    public async Task A_discovered_ecu_can_be_read_alone()
    {
        await using var manager = Manager((0x7E8, Engine), (0x7E9, Second));
        var service = new DiagnosticService(manager);
        var session = await StartAsync(service);

        var dtcs = await service.ReadDtcsAsync(session, "can:7E9", None);
        var live = await service.ReadLiveDataAsync(session, "can:7E8", [], None);

        Assert.Equal("P0700", Assert.Single(dtcs.Data!).Code);
        Assert.Equal(OperationStatus.Success, live.Status);
        Assert.Equal(1726, Assert.Single(live.Data!).Value);
    }

    [Theory]
    [InlineData("can:7E0")]
    [InlineData("can:07E8")]
    [InlineData("can:XYZ")]
    [InlineData("engine")]
    public async Task An_id_outside_the_obd2_range_is_an_unknown_ecu(string ecuId)
    {
        await using var manager = Manager((0x7E8, Engine));
        var service = new DiagnosticService(manager);
        var session = await StartAsync(service);

        var result = await service.ReadDtcsAsync(session, ecuId, None);

        Assert.Equal("UnknownEcu", result.ErrorCode);
    }

    private static VciConnectionManager Manager(params (uint ResponseId, Func<byte[], byte[]?> Respond)[] ecus) =>
        new(
            new IsoTpVciAdapter(
                new AdapterInfo("multi", "SIMULATED multi ECU adapter", "Test", "Test", "0", []),
                () => new Bus(ecus),
                new IsoTpOptions(0x7E0, 0x7E8, false),
                true),
            Options);

    private static async Task<Guid> StartAsync(DiagnosticService service)
    {
        var session = await service.StartSessionAsync("multi", null, None);
        Assert.NotNull(session.Data);
        return session.Data.SessionId;
    }

    /// <summary>Single-frame exchanges only. Every ECU answers the functional discovery request.</summary>
    private sealed class Bus((uint ResponseId, Func<byte[], byte[]?> Respond)[] ecus) : ICanChannel
    {
        private readonly Channel<CanFrame> _incoming = Channel.CreateUnbounded<CanFrame>();

        public Task SendAsync(CanFrame frame, CancellationToken ct)
        {
            var request = frame.Data[1..(1 + (frame.Data[0] & 0x0F))];
            foreach (var (responseId, respond) in ecus)
            {
                if (frame.Id == Obd2CanIds.FunctionalRequest)
                {
                    Reply(responseId, [0x41, 0x00, 0x00, 0x00, 0x00, 0x00]);
                }
                else if (frame.Id == responseId - Obd2CanIds.ResponseOffset && respond(request) is { } response)
                {
                    Reply(responseId, response);
                }
            }

            return Task.CompletedTask;
        }

        public async Task<CanFrame> ReceiveAsync(CancellationToken ct) => await _incoming.Reader.ReadAsync(ct);

        public Task DiscardReceivedAsync(CancellationToken ct)
        {
            while (_incoming.Reader.TryRead(out _))
            {
            }

            return Task.CompletedTask;
        }

        private void Reply(uint id, byte[] payload) =>
            _incoming.Writer.TryWrite(new CanFrame(id, false, [(byte)payload.Length, .. payload]));
    }
}
