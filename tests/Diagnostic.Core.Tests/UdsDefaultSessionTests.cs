using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: UDS DiagnosticSessionControl 10 01 with scripted simulated responses. Only the raw timing fields
/// are asserted: the units of P2 and P2* are not verified (see src/Diagnostic.Protocols/SOURCES.md).
/// </summary>
public class UdsDefaultSessionTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DiagnosticOptions Fast = new() { RequestTimeout = TimeSpan.FromMilliseconds(100) };

    private static async Task<(VciConnectionManager Manager, MockVciAdapter Adapter)> ConnectAsync(
        Func<byte[], byte[]?>? responder = null, DiagnosticOptions? options = null)
    {
        var adapter = new MockVciAdapter();
        if (responder is not null)
        {
            adapter.ResponseOverride = responder;
        }

        var manager = new VciConnectionManager(adapter, options);
        var connected = await manager.ConnectAsync(SimulatedVehicles.Sedan.AdapterId, None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        return (manager, adapter);
    }

    [Fact]
    public void Request_is_10_01()
    {
        Assert.Equal(new byte[] { 0x10, 0x01 }, UdsSessionControl.StartDefaultSession());
    }

    [Theory]
    [InlineData("5001003213 88", 0x0032, 0x1388)]
    [InlineData("500100000000", 0x0000, 0x0000)]
    [InlineData("5001FFFFFFFF", 0xFFFF, 0xFFFF)]
    [InlineData("500101020304", 0x0102, 0x0304)]
    public void Timing_fields_are_read_as_received_high_byte_first(string hex, int p2, int p2Star)
    {
        var parsed = UdsSessionControl.ParseDefaultSessionResponse(Convert.FromHexString(hex.Replace(" ", string.Empty)));

        Assert.Equal(OperationStatus.Success, parsed.Status);
        Assert.Equal(new UdsSessionInfo(0x01, (ushort)p2, (ushort)p2Star), parsed.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("50")]
    [InlineData("5001")]
    [InlineData("500100")]
    [InlineData("5001003213")]
    [InlineData("500100321388FF")]
    [InlineData("500200321388")]
    [InlineData("500000321388")]
    [InlineData("508100321388")]
    [InlineData("510100321388")]
    [InlineData("00")]
    public void Truncated_or_wrong_responses_are_invalid_and_carry_no_value(string hex)
    {
        var parsed = UdsSessionControl.ParseDefaultSessionResponse(Convert.FromHexString(hex));

        Assert.Equal(OperationStatus.InvalidResponse, parsed.Status);
        Assert.Null(parsed.Value);
    }

    [Theory]
    [InlineData(0x11, OperationStatus.Unsupported)]
    [InlineData(0x12, OperationStatus.Unsupported)]
    [InlineData(0x13, OperationStatus.Failed)]
    [InlineData(0x22, OperationStatus.Failed)]
    [InlineData(0x7E, OperationStatus.NotApplicable)]
    [InlineData(0x7F, OperationStatus.NotApplicable)]
    [InlineData(0x78, OperationStatus.Failed)]
    public void Negative_response_is_never_success_and_keeps_the_original_bytes(int code, OperationStatus status)
    {
        var parsed = UdsSessionControl.ParseDefaultSessionResponse([0x7F, 0x10, (byte)code]);

        Assert.Equal(status, parsed.Status);
        Assert.Null(parsed.Value);
        Assert.Equal(ServiceResponse.NegativeResponseErrorCode, parsed.ErrorCode);
        Assert.Equal($"7F 10 {code:X2}", parsed.Message);
    }

    [Theory]
    [InlineData("7F")]
    [InlineData("7F10")]
    [InlineData("7F2212")]
    [InlineData("7F10120000")]
    public void Malformed_negative_response_is_invalid(string hex)
    {
        var parsed = UdsSessionControl.ParseDefaultSessionResponse(Convert.FromHexString(hex));

        Assert.Equal(OperationStatus.InvalidResponse, parsed.Status);
        Assert.Null(parsed.Value);
    }

    [Fact]
    public async Task Reader_sends_10_01_and_returns_the_session_info()
    {
        byte[]? seen = null;
        var (manager, _) = await ConnectAsync(request =>
        {
            seen = request;
            return [0x50, 0x01, 0x00, 0x32, 0x01, 0xF4];
        });
        await using var owner = manager;

        var result = await new UdsReader(manager).StartDefaultSessionAsync(None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.Equal(new UdsSessionInfo(0x01, 0x0032, 0x01F4), result.Data);
        Assert.Equal(new byte[] { 0x10, 0x01 }, seen);
    }

    [Fact]
    public async Task Reader_reports_unsupported_when_the_ecu_does_not_offer_the_service()
    {
        // The plain mock adapter has no session service: it answers 7F 10 11.
        var (manager, _) = await ConnectAsync();
        await using var owner = manager;

        var result = await new UdsReader(manager).StartDefaultSessionAsync(None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Reader_reports_invalid_response_for_a_short_answer()
    {
        var (manager, _) = await ConnectAsync(_ => [0x50, 0x01, 0x00, 0x32]);
        await using var owner = manager;

        var result = await new UdsReader(manager).StartDefaultSessionAsync(None);

        Assert.Equal(OperationStatus.InvalidResponse, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Reader_reports_timeout_for_a_silent_ecu()
    {
        var (manager, adapter) = await ConnectAsync(options: Fast);
        await using var owner = manager;
        adapter.Fault = MockFault.NoResponse;

        var result = await new UdsReader(manager).StartDefaultSessionAsync(None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Reader_reports_cancelled_without_data()
    {
        var (manager, _) = await ConnectAsync();
        await using var owner = manager;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await new UdsReader(manager).StartDefaultSessionAsync(cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Reader_reports_a_lost_connection_then_not_connected()
    {
        var (manager, adapter) = await ConnectAsync();
        await using var owner = manager;
        var reader = new UdsReader(manager);
        adapter.Fault = MockFault.Disconnect;

        var lost = await reader.StartDefaultSessionAsync(None);
        var after = await reader.StartDefaultSessionAsync(None);

        Assert.Equal(OperationStatus.TransportError, lost.Status);
        Assert.Equal(OperationStatus.NotConnected, after.Status);
    }

    [Fact]
    public async Task Reader_reports_not_connected_without_a_connection()
    {
        await using var manager = new VciConnectionManager(new MockVciAdapter());

        var result = await new UdsReader(manager).StartDefaultSessionAsync(None);

        Assert.Equal(OperationStatus.NotConnected, result.Status);
        Assert.Null(result.Data);
    }
}
