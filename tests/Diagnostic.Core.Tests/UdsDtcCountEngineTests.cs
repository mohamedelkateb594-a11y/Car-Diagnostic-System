using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: UDS 19 01 through <see cref="VciConnectionManager"/> and <see cref="UdsReader"/> with scripted
/// simulated responses. Scripted bytes are test inputs, not verified ECU behaviour: the 59 01 layout is only
/// partly confirmed (see src/Diagnostic.Protocols/SOURCES.md).
/// </summary>
public class UdsDtcCountEngineTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly DiagnosticOptions Fast = new() { RequestTimeout = TimeSpan.FromMilliseconds(100) };

    private static async Task<(VciConnectionManager Manager, MockVciAdapter Adapter)> ConnectAsync(
        DiagnosticOptions? options = null)
    {
        var adapter = new MockVciAdapter();
        var manager = new VciConnectionManager(adapter, options);
        var connected = await manager.ConnectAsync(SimulatedVehicles.Sedan.AdapterId, None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        return (manager, adapter);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x08)]
    [InlineData(0xFF)]
    public async Task Request_carries_the_status_mask_unchanged(int mask)
    {
        var (manager, adapter) = await ConnectAsync();
        await using var owner = manager;
        byte[]? seen = null;
        adapter.ResponseOverride = request =>
        {
            seen = request;
            return [0x59, 0x01, 0xFF, 0x01, 0x00, 0x00];
        };

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync((byte)mask, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(new byte[] { 0x19, 0x01, (byte)mask }, seen);
    }

    [Theory]
    [InlineData("5901FF010000", 0)]
    [InlineData("5901FF010001", 1)]
    [InlineData("5901FF0100FF", 255)]
    [InlineData("5901FF010100", 256)]
    [InlineData("5901FF01FFFF", 65535)]
    public async Task Count_boundaries_are_read_from_two_bytes(string hex, int expected)
    {
        var (manager, adapter) = await ConnectAsync();
        await using var owner = manager;
        adapter.ResponseOverride = _ => Convert.FromHexString(hex);

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(expected, result.Data?.Count);
    }

    [Fact]
    public async Task Format_identifier_and_availability_mask_are_reported_as_received()
    {
        var (manager, adapter) = await ConnectAsync();
        await using var owner = manager;
        adapter.ResponseOverride = _ => [0x59, 0x01, 0x2C, 0x7B, 0x00, 0x02];

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(new UdsDtcCount(0x2C, 0x7B, 2), result.Data);
    }

    [Theory]
    [InlineData("")]
    [InlineData("59")]
    [InlineData("5901")]
    [InlineData("5901FF")]
    [InlineData("5901FF01")]
    [InlineData("5901FF0100")]
    [InlineData("5901FF01000000")]
    [InlineData("5902FF010000")]
    [InlineData("6901FF010000")]
    [InlineData("00")]
    public async Task Truncated_or_wrong_responses_are_invalid_and_carry_no_data(string hex)
    {
        var (manager, adapter) = await ConnectAsync();
        await using var owner = manager;
        adapter.ResponseOverride = _ => Convert.FromHexString(hex);

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(OperationStatus.InvalidResponse, result.Status);
        Assert.Null(result.Data);
    }

    [Theory]
    [InlineData(0x11, OperationStatus.Unsupported)]
    [InlineData(0x12, OperationStatus.Unsupported)]
    [InlineData(0x13, OperationStatus.Failed)]
    [InlineData(0x22, OperationStatus.Failed)]
    [InlineData(0x31, OperationStatus.Failed)]
    [InlineData(0x33, OperationStatus.Failed)]
    [InlineData(0x78, OperationStatus.Failed)] // response-pending waiting is not implemented
    public async Task Negative_response_is_never_success_and_keeps_the_original_bytes(int code, OperationStatus status)
    {
        var (manager, adapter) = await ConnectAsync();
        await using var owner = manager;
        adapter.ResponseOverride = _ => [0x7F, 0x19, (byte)code];

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(status, result.Status);
        Assert.Null(result.Data);
        Assert.Equal(ServiceResponse.NegativeResponseErrorCode, result.ErrorCode);
        Assert.Equal($"7F 19 {code:X2}", result.Message);
    }

    [Theory]
    [InlineData("7F")]
    [InlineData("7F19")]
    [InlineData("7F2212")]
    [InlineData("7F191200")]
    public async Task Malformed_negative_response_is_invalid(string hex)
    {
        var (manager, adapter) = await ConnectAsync();
        await using var owner = manager;
        adapter.ResponseOverride = _ => Convert.FromHexString(hex);

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(OperationStatus.InvalidResponse, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Silent_ecu_gives_timeout()
    {
        var (manager, adapter) = await ConnectAsync(Fast);
        await using var owner = manager;
        adapter.Fault = MockFault.NoResponse;

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Reader_works_again_after_a_timeout()
    {
        var (manager, adapter) = await ConnectAsync(Fast);
        await using var owner = manager;
        var reader = new UdsReader(manager);
        adapter.Fault = MockFault.NoResponse;
        await reader.CountDtcsByStatusMaskAsync(0xFF, None);
        adapter.Fault = MockFault.None;
        adapter.ResponseOverride = _ => [0x59, 0x01, 0xFF, 0x01, 0x00, 0x04];

        var result = await reader.CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(4, result.Data?.Count);
    }

    [Fact]
    public async Task Cancelled_token_gives_cancelled_without_data()
    {
        var (manager, _) = await ConnectAsync();
        await using var owner = manager;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Without_a_connection_the_request_is_not_connected()
    {
        await using var manager = new VciConnectionManager(new MockVciAdapter());

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(OperationStatus.NotConnected, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Lost_connection_is_a_transport_error_then_not_connected()
    {
        var (manager, adapter) = await ConnectAsync();
        await using var owner = manager;
        var reader = new UdsReader(manager);
        adapter.Fault = MockFault.Disconnect;

        var lost = await reader.CountDtcsByStatusMaskAsync(0xFF, None);
        var after = await reader.CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(OperationStatus.TransportError, lost.Status);
        Assert.Equal(OperationStatus.NotConnected, after.Status);
    }

    [Fact]
    public async Task Disconnected_session_cannot_send()
    {
        var (manager, _) = await ConnectAsync();
        await using var owner = manager;
        await manager.DisconnectAsync(None);

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(OperationStatus.NotConnected, result.Status);
    }

    [Fact]
    public async Task Adapter_without_uds_data_is_unsupported_not_a_count()
    {
        // The plain mock adapter has no UDS data: it answers 7F 19 11 (service not supported).
        var (manager, _) = await ConnectAsync();
        await using var owner = manager;

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Null(result.Data);
    }
}
