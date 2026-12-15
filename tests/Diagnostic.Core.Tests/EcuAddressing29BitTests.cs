using System.Threading.Channels;
using Adapters.IsoTp;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: several simulated ECUs on one simulated 29-bit CAN bus (normal fixed addressing, single frames).
/// Nothing here is verified on a real vehicle.
/// </summary>
public class EcuAddressing29BitTests
{
    private const uint EcuA = 0x18DAF110;
    private const uint EcuB = 0x18DAF118;
    private const uint EcuC = 0x18DAF11A;

    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly DiagnosticOptions Options = new()
    {
        EcuDiscoveryWindow = TimeSpan.FromMilliseconds(200),
        RequestTimeout = TimeSpan.FromMilliseconds(300),
    };

    // RPM only (PID 0C), raw 1A F8 = 1726, one stored code P0133.
    private static byte[]? Engine(byte[] request) => request switch
    {
        [0x01, 0x00] => [0x41, 0x00, 0x00, 0x10, 0x00, 0x00],
        [0x01, 0x0C] => [0x41, 0x0C, 0x1A, 0xF8],
        [0x03] => [0x43, 0x01, 0x01, 0x33],
        [0x07] => [0x47, 0x00],
        _ => [0x09, 0x00] == request ? [0x49, 0x00, 0x00, 0x00, 0x00, 0x00] : [0x7F, request[0], 0x11],
    };

    private static byte[]? Rejecting(byte[] request) => [0x7F, request[0], 0x11];

    private static byte[]? Silent(byte[] request) => null;

    [Fact]
    public async Task Scan_reads_each_29_bit_ecu_and_a_rejecting_or_silent_one_does_not_stop_it()
    {
        await using var manager = Manager((EcuA, Engine), (EcuB, Rejecting), (EcuC, Silent));
        var service = new DiagnosticService(manager);
        var session = await StartAsync(service);

        var scan = await service.FullScanAsync(session, None);

        Assert.Equal(OperationStatus.PartialSuccess, scan.Status);
        Assert.NotNull(scan.Data);
        var byId = scan.Data.ToDictionary(e => e.EcuId);
        Assert.Equal(3, byId.Count);
        Assert.Equal(EcuScanStatus.Responded, byId["can:18DAF110"].Status);
        Assert.Equal("P0133", Assert.Single(byId["can:18DAF110"].Dtcs).Code);
        Assert.Equal(EcuScanStatus.Unsupported, byId["can:18DAF118"].Status);
        Assert.Empty(byId["can:18DAF118"].Dtcs);
        Assert.Equal(EcuScanStatus.NoResponse, byId["can:18DAF11A"].Status);
    }

    [Fact]
    public async Task A_single_29_bit_ecu_can_be_read_alone_for_codes_and_live_data()
    {
        await using var manager = Manager((EcuA, Engine), (EcuB, Rejecting));
        var service = new DiagnosticService(manager);
        var session = await StartAsync(service);

        var dtcs = await service.ReadDtcsAsync(session, "can:18DAF110", None);
        var live = await service.ReadLiveDataAsync(session, "can:18DAF110", [], None);

        Assert.Equal("can:18DAF110", Assert.Single(dtcs.Data!).EcuId);
        Assert.Equal(OperationStatus.Success, live.Status);
        Assert.Equal(1726, Assert.Single(live.Data!).Value);
    }

    [Fact]
    public async Task A_negative_response_to_live_data_is_never_success_and_has_no_data()
    {
        await using var manager = Manager((EcuA, Engine), (EcuB, Rejecting));
        var service = new DiagnosticService(manager);
        var session = await StartAsync(service);

        var live = await service.ReadLiveDataAsync(session, "can:18DAF118", [], None);

        Assert.Equal(OperationStatus.Unsupported, live.Status);
        Assert.Null(live.Data);
        Assert.Equal(ServiceResponse.NegativeResponseErrorCode, live.ErrorCode);
    }

    [Theory]
    [InlineData("can:7E8")]
    [InlineData("can:18DAF1")]
    [InlineData("can:18DAF110X")]
    [InlineData("can:18DA10F1")]
    public async Task An_id_that_is_not_a_29_bit_response_id_is_an_unknown_ecu(string ecuId)
    {
        await using var manager = Manager((EcuA, Engine));
        var service = new DiagnosticService(manager);
        var session = await StartAsync(service);

        var result = await service.ReadDtcsAsync(session, ecuId, None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("UnknownEcu", result.ErrorCode);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Identification_lists_every_ecu_with_its_own_status_and_invents_nothing()
    {
        await using var manager = Manager((EcuA, Engine), (EcuB, Rejecting), (EcuC, Silent));
        var service = new DiagnosticService(manager);
        var session = await StartAsync(service);

        var result = await new EcuIdentifier(service).IdentifyAsync(session, None);

        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.NotNull(result.Data);
        var byId = result.Data.ToDictionary(i => i.Ecu.EcuId);
        Assert.Equal(3, byId.Count);
        Assert.All(byId.Values, i => Assert.True(i.Ecu.IsReadable));
        Assert.All(byId.Values, i => Assert.NotEqual(OperationStatus.Success, i.InfoStatus));
        Assert.Equal(OperationStatus.Timeout, byId["can:18DAF11A"].InfoStatus);
        Assert.NotNull(byId["can:18DAF118"].Info);
    }

    [Fact]
    public async Task Identification_without_any_ecu_reports_the_discovery_failure_and_no_data()
    {
        await using var manager = Manager();
        var service = new DiagnosticService(manager);
        var session = await StartAsync(service);

        var result = await new EcuIdentifier(service).IdentifyAsync(session, None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Null(result.Data);
    }

    private static VciConnectionManager Manager(params (uint ResponseId, Func<byte[], byte[]?> Respond)[] ecus) =>
        new(
            new IsoTpVciAdapter(
                new AdapterInfo("multi29", "SIMULATED 29-bit multi ECU adapter", "Test", "Test", "0", []),
                () => new Bus(ecus),
                new IsoTpOptions(0x18DA10F1, 0x18DAF110, true),
                true),
            Options);

    private static async Task<Guid> StartAsync(DiagnosticService service)
    {
        var session = await service.StartSessionAsync("multi29", null, None);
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
                if (frame.Id == Obd2CanIds.ExtendedFunctionalRequest)
                {
                    Reply(responseId, [0x41, 0x00, 0x00, 0x00, 0x00, 0x00]);
                }
                else if (frame.Id == Obd2CanIds.ExtendedRequest((byte)(responseId & 0xFF))
                    && respond(request) is { } response)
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
            _incoming.Writer.TryWrite(new CanFrame(id, true, [(byte)payload.Length, .. payload]));
    }
}
