using Adapters.Mock;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: per-ECU UDS reads with scripted simulated responses.</summary>
public class UdsEcuReaderTests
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
    public async Task Read_data_by_identifier_sends_22_and_returns_the_data()
    {
        byte[]? seen = null;
        var (manager, _) = await ConnectAsync(request =>
        {
            seen = request;
            return [0x62, 0xF1, 0x87, 0x41, 0x42];
        });
        await using var owner = manager;

        var result = await new UdsEcuReader(manager)
            .ReadDataByIdentifierAsync(DiagnosticService.Obd2EcuId, 0xF187, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.Equal(new byte[] { 0x41, 0x42 }, result.Data);
        Assert.Equal(new byte[] { 0x22, 0xF1, 0x87 }, seen);
    }

    [Fact]
    public async Task Tester_present_sends_3E_00()
    {
        byte[]? seen = null;
        var (manager, _) = await ConnectAsync(request =>
        {
            seen = request;
            return [0x7E, 0x00];
        });
        await using var owner = manager;

        var result = await new UdsEcuReader(manager).TesterPresentAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.Data);
        Assert.Equal(new byte[] { 0x3E, 0x00 }, seen);
    }

    [Fact]
    public async Task Negative_response_is_never_success()
    {
        var (manager, _) = await ConnectAsync(_ => [0x7F, 0x22, 0x31]);
        await using var owner = manager;

        var result = await new UdsEcuReader(manager)
            .ReadDataByIdentifierAsync(DiagnosticService.Obd2EcuId, 0xF187, None);

        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Null(result.Data);
        Assert.Equal("NegativeResponse", result.ErrorCode);
    }

    [Fact]
    public async Task Silent_ecu_is_a_timeout()
    {
        var (manager, adapter) = await ConnectAsync(options: Fast);
        await using var owner = manager;
        adapter.Fault = MockFault.NoResponse;

        var result = await new UdsEcuReader(manager).TesterPresentAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
    }

    [Fact]
    public async Task Cancelled_token_is_reported_as_cancelled()
    {
        var (manager, _) = await ConnectAsync(_ => [0x7E, 0x00]);
        await using var owner = manager;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await new UdsEcuReader(manager).TesterPresentAsync(DiagnosticService.Obd2EcuId, cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
    }

    [Fact]
    public async Task Without_a_connection_the_result_is_not_connected()
    {
        await using var manager = new VciConnectionManager(new MockVciAdapter());

        var result = await new UdsEcuReader(manager).TesterPresentAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.NotConnected, result.Status);
    }

    [Fact]
    public async Task An_ecu_the_adapter_cannot_address_is_unknown_and_nothing_is_sent()
    {
        byte[]? seen = null;
        var (manager, _) = await ConnectAsync(request =>
        {
            seen = request;
            return [0x7E, 0x00];
        });
        await using var owner = manager;
        var reader = new UdsEcuReader(manager);

        var tester = await reader.TesterPresentAsync("can:7E9", None);
        var data = await reader.ReadDataByIdentifierAsync("can:18DAF110", 0xF187, None);
        var count = await reader.CountDtcsByStatusMaskAsync("nope", 0x08, None);
        var dtcs = await reader.ReadDtcsByStatusMaskAsync("can:7E8", 0x08, None);

        Assert.All(
            new[] { tester.Status, data.Status, count.Status, dtcs.Status },
            status => Assert.Equal(OperationStatus.Unsupported, status));
        Assert.All(
            new[] { tester.ErrorCode, data.ErrorCode, count.ErrorCode, dtcs.ErrorCode },
            code => Assert.Equal("UnknownEcu", code));
        Assert.Null(seen);
    }
}
