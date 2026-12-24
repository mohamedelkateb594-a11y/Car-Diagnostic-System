using System.Collections.Concurrent;
using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: OBD-II service 04 with scripted simulated responses. No real clear is performed.</summary>
public class DtcClearerTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DiagnosticOptions Fast = new() { RequestTimeout = TimeSpan.FromMilliseconds(100) };

    private sealed record Setup(VciConnectionManager Manager, MockVciAdapter Adapter, ConcurrentQueue<byte[]> Seen);

    private static async Task<Setup> ConnectAsync(Func<byte[], byte[]?>? responder = null, DiagnosticOptions? options = null)
    {
        var adapter = new MockVciAdapter();
        var seen = new ConcurrentQueue<byte[]>();
        if (responder is not null)
        {
            adapter.ResponseOverride = request =>
            {
                seen.Enqueue(request);
                return responder(request);
            };
        }

        var manager = new VciConnectionManager(adapter, options);
        var connected = await manager.ConnectAsync(SimulatedVehicles.Sedan.AdapterId, None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        return new Setup(manager, adapter, seen);
    }

    [Fact]
    public void Request_is_the_single_byte_04()
    {
        Assert.Equal(new byte[] { 0x04 }, Obd2ClearDtcs.Request());
    }

    [Fact]
    public void Response_44_is_accepted()
    {
        var parsed = Obd2ClearDtcs.ParseResponse([0x44]);

        Assert.Equal(OperationStatus.Success, parsed.Status);
        Assert.True(parsed.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("4400")]
    [InlineData("54")]
    [InlineData("43")]
    [InlineData("00")]
    [InlineData("7F04")]
    [InlineData("7F0311")]
    [InlineData("7F041100")]
    public void Malformed_or_wrong_responses_are_invalid(string hex)
    {
        var parsed = Obd2ClearDtcs.ParseResponse(Convert.FromHexString(hex));

        Assert.Equal(OperationStatus.InvalidResponse, parsed.Status);
        Assert.False(parsed.Value);
    }

    [Theory]
    [InlineData(0x11, OperationStatus.Unsupported)]
    [InlineData(0x12, OperationStatus.Unsupported)]
    [InlineData(0x22, OperationStatus.Failed)]
    [InlineData(0x78, OperationStatus.Failed)]
    [InlineData(0x31, OperationStatus.Failed)]
    public void Negative_response_is_never_success_and_keeps_the_original_bytes(int code, OperationStatus status)
    {
        var parsed = Obd2ClearDtcs.ParseResponse([0x7F, 0x04, (byte)code]);

        Assert.Equal(status, parsed.Status);
        Assert.False(parsed.Value);
        Assert.Equal(ServiceResponse.NegativeResponseErrorCode, parsed.ErrorCode);
        Assert.Equal($"7F 04 {code:X2}", parsed.Message);
    }

    [Fact]
    public async Task Without_confirmation_nothing_is_sent()
    {
        var setup = await ConnectAsync(_ => [0x44]);
        await using var owner = setup.Manager;

        var result = await new DtcClearer(setup.Manager).ClearAsync(false, None);

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal(DtcClearer.ConfirmationRequiredCode, result.ErrorCode);
        Assert.False(result.Data);
        Assert.Empty(setup.Seen);
    }

    [Fact]
    public async Task Confirmed_clear_reads_the_speed_then_sends_04_and_reports_success_on_44()
    {
        var setup = await ConnectAsync(_ => [0x44]);
        await using var owner = setup.Manager;

        var result = await new DtcClearer(setup.Manager).ClearAsync(true, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.Data);
        Assert.True(result.IsSimulated);
        Assert.Equal(new[] { "010D", "04" }, setup.Seen.Select(Convert.ToHexString));
    }

    [Fact]
    public async Task Rejection_by_the_ecu_is_not_success()
    {
        var setup = await ConnectAsync(_ => [0x7F, 0x04, 0x22]);
        await using var owner = setup.Manager;

        var result = await new DtcClearer(setup.Manager).ClearAsync(true, None);

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.False(result.Data);
        Assert.Equal("7F 04 22", result.Message);
    }

    [Fact]
    public async Task Simulated_adapter_without_clear_support_is_unsupported_not_a_fake_success()
    {
        // The plain mock adapter does not implement service 04: it answers 7F 04 11.
        var setup = await ConnectAsync();
        await using var owner = setup.Manager;

        var result = await new DtcClearer(setup.Manager).ClearAsync(true, None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.False(result.Data);
    }

    [Fact]
    public async Task Silent_ecu_gives_timeout()
    {
        var setup = await ConnectAsync(options: Fast);
        await using var owner = setup.Manager;
        setup.Adapter.Fault = MockFault.NoResponse;

        var result = await new DtcClearer(setup.Manager).ClearAsync(true, None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.False(result.Data);
    }

    [Fact]
    public async Task Cancelled_token_gives_cancelled()
    {
        var setup = await ConnectAsync(_ => [0x44]);
        await using var owner = setup.Manager;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await new DtcClearer(setup.Manager).ClearAsync(true, cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Empty(setup.Seen);
    }

    [Fact]
    public async Task Lost_connection_is_a_transport_error_then_not_connected()
    {
        var setup = await ConnectAsync(_ => [0x44]);
        await using var owner = setup.Manager;
        var clearer = new DtcClearer(setup.Manager);
        setup.Adapter.Fault = MockFault.Disconnect;

        var lost = await clearer.ClearAsync(true, None);
        var after = await clearer.ClearAsync(true, None);

        Assert.Equal(OperationStatus.TransportError, lost.Status);
        Assert.False(lost.Data);
        Assert.Equal(OperationStatus.NotConnected, after.Status);
    }

    [Fact]
    public async Task Without_a_connection_the_clear_is_not_connected()
    {
        await using var manager = new VciConnectionManager(new MockVciAdapter());

        var result = await new DtcClearer(manager).ClearAsync(true, None);

        Assert.Equal(OperationStatus.NotConnected, result.Status);
    }
}
