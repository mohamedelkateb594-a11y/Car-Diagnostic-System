using System.Text;
using System.Threading.Channels;
using Adapters.IsoTp;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: VIN and permanent-code reads from several simulated ECUs on one simulated CAN bus, 11-bit and
/// 29-bit, through an adapter that supports ECU addressing (the ISO-TP adapter). The VIN answer is longer than a
/// single frame, so it also runs through ISO-TP first/consecutive frames. The 4A layout is the assumed one (see
/// src/Diagnostic.Protocols/Obd2/SOURCES.md); nothing here is verified on a real vehicle.
/// </summary>
public class MultiEcuPermanentDtcAndVinTests
{
    private const string TestVin = "1HGCM82633A004352";
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly DiagnosticOptions Options = new()
    {
        EcuDiscoveryWindow = TimeSpan.FromMilliseconds(200),
        RequestTimeout = TimeSpan.FromMilliseconds(300),
    };

    private static byte[] VinAnswer => [0x49, 0x02, 0x01, .. Encoding.ASCII.GetBytes(TestVin)];

    // First ECU: has the VIN and one permanent code. Everything else is rejected with 7F xx 11.
    private static byte[]? First(byte[] request) => request switch
    {
        [0x09, 0x02] => VinAnswer,
        [0x0A] => [0x4A, 0x01, 0x01, 0x33],
        [0x22, 0xF1, 0x87] => [0x62, 0xF1, 0x87, .. "ENGINE-PART"u8],
        [0x19, 0x01, _] => [0x59, 0x01, 0xFF, 0x01, 0x00, 0x01],
        [0x19, 0x02, _] => [0x59, 0x02, 0xFF, 0x01, 0x33, 0x00, 0x08],
        [0x3E, 0x00] => [0x7E, 0x00],
        _ => [0x7F, request[0], 0x11],
    };

    // Second ECU: no VIN (rejects with 12) and no permanent code.
    private static byte[]? Second(byte[] request) => request switch
    {
        [0x09, 0x02] => [0x7F, 0x09, 0x12],
        [0x0A] => [0x4A, 0x00],
        [0x22, ..] => [0x7F, 0x22, 0x31],
        [0x19, ..] => [0x7F, 0x19, 0x11],
        [0x3E, ..] => [0x7F, 0x3E, 0x11],
        _ => [0x7F, request[0], 0x11],
    };

    private static byte[]? Silent(byte[] request) => null;

    private static (string A, string B, string C) Ids(bool extended) => extended
        ? ("can:18DAF110", "can:18DAF118", "can:18DAF11A")
        : ("can:7E8", "can:7E9", "can:7EA");

    private static async Task<VciConnectionManager> ConnectedAsync(bool extended)
    {
        (uint ResponseId, Func<byte[], byte[]?> Respond)[] ecus;
        if (extended)
        {
            ecus = [(0x18DAF110, First), (0x18DAF118, Second), (0x18DAF11A, Silent)];
        }
        else
        {
            ecus = [(0x7E8, First), (0x7E9, Second), (0x7EA, Silent)];
        }

        var options = extended ? new IsoTpOptions(0x18DA10F1, 0x18DAF110, true) : new IsoTpOptions(0x7E0, 0x7E8, false);
        var manager = new VciConnectionManager(
            new IsoTpVciAdapter(
                new AdapterInfo("multi", "SIMULATED multi ECU adapter", "Test", "Test", "0", []),
                () => new Bus(ecus, extended),
                options,
                true),
            Options);
        var session = await new DiagnosticService(manager).StartSessionAsync("multi", null, None);
        Assert.NotNull(session.Data);
        return manager;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Permanent_codes_are_read_from_each_ecu_separately(bool extended)
    {
        var (a, b, c) = Ids(extended);
        await using var manager = await ConnectedAsync(extended);
        var reader = new PermanentDtcReader(manager);

        var first = await reader.ReadAsync(a, None);
        var second = await reader.ReadAsync(b, None);
        var third = await reader.ReadAsync(c, None);

        Assert.Equal(OperationStatus.Success, first.Status);
        Assert.Equal(new[] { "P0133" }, first.Data);
        Assert.Equal(OperationStatus.Success, second.Status);
        Assert.NotNull(second.Data);
        Assert.Empty(second.Data);
        Assert.Equal(OperationStatus.Timeout, third.Status);
        Assert.Null(third.Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_vin_is_read_from_each_ecu_separately(bool extended)
    {
        var (a, b, c) = Ids(extended);
        await using var manager = await ConnectedAsync(extended);
        var reader = new EcuVinReader(manager);

        var first = await reader.ReadAsync(a, None);
        var second = await reader.ReadAsync(b, None);
        var third = await reader.ReadAsync(c, None);

        Assert.Equal(OperationStatus.Success, first.Status);
        Assert.Equal(TestVin, first.Data);
        Assert.Equal(OperationStatus.Unsupported, second.Status);
        Assert.Null(second.Data);
        Assert.Equal("7F 09 12", second.Message);
        Assert.Equal(OperationStatus.Timeout, third.Status);
        Assert.Null(third.Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Alternating_reads_never_mix_up_the_answers_of_two_ecus(bool extended)
    {
        var (a, b, _) = Ids(extended);
        await using var manager = await ConnectedAsync(extended);
        var permanent = new PermanentDtcReader(manager);
        var vin = new EcuVinReader(manager);

        var vinA = await vin.ReadAsync(a, None);
        var permanentB = await permanent.ReadAsync(b, None);
        var permanentA = await permanent.ReadAsync(a, None);
        var vinB = await vin.ReadAsync(b, None);

        Assert.Equal(TestVin, vinA.Data);
        Assert.Empty(permanentB.Data!);
        Assert.Equal(new[] { "P0133" }, permanentA.Data);
        Assert.Null(vinB.Data);
        Assert.Equal(OperationStatus.Unsupported, vinB.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uds_data_by_identifier_is_routed_to_the_selected_ecu(bool extended)
    {
        var (a, b, c) = Ids(extended);
        await using var manager = await ConnectedAsync(extended);
        var reader = new UdsEcuReader(manager);

        var first = await reader.ReadDataByIdentifierAsync(a, 0xF187, None);
        var second = await reader.ReadDataByIdentifierAsync(b, 0xF187, None);
        var third = await reader.ReadDataByIdentifierAsync(c, 0xF187, None);

        Assert.Equal(OperationStatus.Success, first.Status);
        Assert.Equal("ENGINE-PART", Encoding.ASCII.GetString(first.Data!));

        // NRC 0x31 is RequestOutOfRange. ServiceResponse intentionally maps it to Failed,
        // not Unsupported; preserve the negative-response details and never expose data.
        Assert.Equal(OperationStatus.Failed, second.Status);
        Assert.Equal("NegativeResponse", second.ErrorCode);
        Assert.Equal("7F 22 31", second.Message);
        Assert.Null(second.Data);

        Assert.Equal(OperationStatus.Timeout, third.Status);
        Assert.Null(third.Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uds_dtc_count_and_records_are_routed_to_the_selected_ecu(bool extended)
    {
        var (a, b, c) = Ids(extended);
        await using var manager = await ConnectedAsync(extended);
        var reader = new UdsEcuReader(manager);

        var count = await reader.CountDtcsByStatusMaskAsync(a, 0x08, None);
        var records = await reader.ReadDtcsByStatusMaskAsync(a, 0x08, None);
        var rejected = await reader.ReadDtcsByStatusMaskAsync(b, 0x08, None);
        var silent = await reader.ReadDtcsByStatusMaskAsync(c, 0x08, None);

        // Only that the answer of the addressed ECU arrived; the count's byte order is unverified (see SOURCES.59-01.md).
        Assert.Equal(OperationStatus.Success, count.Status);
        Assert.NotNull(count.Data);
        Assert.Equal(OperationStatus.Success, records.Status);
        Assert.Equal("P0133-00", Assert.Single(records.Data!).Code);
        Assert.Equal(OperationStatus.Unsupported, rejected.Status);
        Assert.Null(rejected.Data);
        Assert.Equal(OperationStatus.Timeout, silent.Status);
        Assert.Null(silent.Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tester_present_is_routed_to_the_selected_ecu(bool extended)
    {
        var (a, b, c) = Ids(extended);
        await using var manager = await ConnectedAsync(extended);
        var reader = new UdsEcuReader(manager);

        var first = await reader.TesterPresentAsync(a, None);
        var second = await reader.TesterPresentAsync(b, None);
        var third = await reader.TesterPresentAsync(c, None);

        Assert.Equal(OperationStatus.Success, first.Status);
        Assert.True(first.Data);
        Assert.Equal(OperationStatus.Unsupported, second.Status);
        Assert.False(second.Data);
        Assert.Equal(OperationStatus.Timeout, third.Status);
        Assert.False(third.Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_uds_reads_keep_each_ecus_response_isolated(bool extended)
    {
        var (a, b, _) = Ids(extended);
        await using var manager = await ConnectedAsync(extended);
        var reader = new UdsEcuReader(manager);

        var didTask = reader.ReadDataByIdentifierAsync(a, 0xF187, None);
        var dtcTask = reader.ReadDtcsByStatusMaskAsync(b, 0x08, None);
        var did = await didTask;
        var dtcs = await dtcTask;

        Assert.Equal(OperationStatus.Success, did.Status);
        Assert.Equal("ENGINE-PART", Encoding.ASCII.GetString(did.Data!));
        Assert.Equal(OperationStatus.Unsupported, dtcs.Status);
        Assert.Null(dtcs.Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_id_of_the_other_identifier_size_is_an_unknown_ecu(bool extended)
    {
        var other = extended ? "can:7E8" : "can:18DAF110";
        await using var manager = await ConnectedAsync(extended);

        var permanent = await new PermanentDtcReader(manager).ReadAsync(other, None);
        var vin = await new EcuVinReader(manager).ReadAsync(other, None);

        Assert.Equal("UnknownEcu", permanent.ErrorCode);
        Assert.Null(permanent.Data);
        Assert.Equal("UnknownEcu", vin.ErrorCode);
        Assert.Null(vin.Data);
    }

    /// <summary>
    /// Simulated bus. Every ECU answers the functional discovery request. A request to one ECU is answered by that
    /// ECU only. Answers up to 7 bytes go out as one frame; longer ones as a first frame, then the consecutive
    /// frames once the tester sends its flow control.
    /// </summary>
    private sealed class Bus((uint ResponseId, Func<byte[], byte[]?> Respond)[] ecus, bool extended) : ICanChannel
    {
        private readonly Channel<CanFrame> _incoming = Channel.CreateUnbounded<CanFrame>();
        private readonly Dictionary<uint, (uint ResponseId, Queue<byte[]> Frames)> _waiting = [];

        public Task SendAsync(CanFrame frame, CancellationToken ct)
        {
            if ((frame.Data[0] & 0xF0) == 0x30)
            {
                if (_waiting.Remove(frame.Id, out var waiting))
                {
                    foreach (var data in waiting.Frames)
                    {
                        _incoming.Writer.TryWrite(new CanFrame(waiting.ResponseId, extended, data));
                    }
                }

                return Task.CompletedTask;
            }

            var request = frame.Data[1..(1 + (frame.Data[0] & 0x0F))];
            var functional = extended ? Obd2CanIds.ExtendedFunctionalRequest : Obd2CanIds.FunctionalRequest;
            foreach (var (responseId, respond) in ecus)
            {
                if (frame.Id == functional)
                {
                    Reply(responseId, [0x41, 0x00, 0x00, 0x00, 0x00, 0x00]);
                }
                else if (frame.Id == RequestIdOf(responseId) && respond(request) is { } response)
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

        private uint RequestIdOf(uint responseId) => extended
            ? Obd2CanIds.ExtendedRequest((byte)(responseId & 0xFF))
            : responseId - Obd2CanIds.ResponseOffset;

        private void Reply(uint responseId, byte[] payload)
        {
            if (payload.Length <= 7)
            {
                _incoming.Writer.TryWrite(new CanFrame(responseId, extended, [(byte)payload.Length, .. payload]));
                return;
            }

            var length = payload.Length;
            _incoming.Writer.TryWrite(
                new CanFrame(responseId, extended, [(byte)(0x10 | (length >> 8)), (byte)length, .. payload[..6]]));
            var frames = new Queue<byte[]>();
            var sequence = 1;
            for (var offset = 6; offset < length; offset += 7)
            {
                var chunk = payload[offset..Math.Min(offset + 7, length)];
                frames.Enqueue([(byte)(0x20 | (sequence++ & 0x0F)), .. chunk]);
            }

            _waiting[RequestIdOf(responseId)] = (responseId, frames);
        }
    }
}
