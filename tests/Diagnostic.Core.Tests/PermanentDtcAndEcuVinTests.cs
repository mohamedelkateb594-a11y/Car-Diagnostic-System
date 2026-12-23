using System.Text;
using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: service 0A and the per-ECU VIN read with scripted simulated responses. The 4A layout is assumed
/// to equal the 43 layout (see src/Diagnostic.Protocols/Obd2/SOURCES.md).
/// </summary>
public class PermanentDtcAndEcuVinTests
{
    private const string TestVin = "1HGCM82633A004352";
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

    private static byte[] VinResponse(string vin) => [0x49, 0x02, 0x01, .. Encoding.ASCII.GetBytes(vin)];

    [Fact]
    public void Permanent_dtc_request_is_0A()
    {
        Assert.Equal(new byte[] { 0x0A }, Obd2PermanentDtcs.Request());
    }

    [Fact]
    public void Permanent_dtc_response_with_count_byte_gives_the_codes()
    {
        var parsed = Obd2PermanentDtcs.ParseResponse([0x4A, 0x02, 0x01, 0x33, 0xC1, 0x00]);

        Assert.Equal(OperationStatus.Success, parsed.Status);
        Assert.Equal(new[] { "P0133", "U0100" }, parsed.Value);
    }

    [Fact]
    public void Permanent_dtc_response_with_zero_count_is_an_empty_list()
    {
        var parsed = Obd2PermanentDtcs.ParseResponse([0x4A, 0x00]);

        Assert.Equal(OperationStatus.Success, parsed.Status);
        Assert.NotNull(parsed.Value);
        Assert.Empty(parsed.Value);
    }

    [Theory]
    [InlineData("4A")] // no count byte
    [InlineData("4A01")] // count without its code
    [InlineData("4A0101")] // half a code; must not be read as P0101
    [InlineData("4A020133")] // one of two codes
    [InlineData("4A02013301")] // second code cut in half
    [InlineData("4A0001")] // data although the count is zero
    [InlineData("4A000000")]
    [InlineData("4A010133C100")] // more codes than counted
    [InlineData("4A0101330000")] // trailing padding
    [InlineData("4A010000")] // counted code is padding
    [InlineData("4A020133 0000")]
    [InlineData("4A013300 00")] // pairs without a count byte
    [InlineData("4AFF0133")]
    [InlineData("430000")] // answer to another service
    [InlineData("7F0A")] // cut negative response
    [InlineData("7F0311")] // negative response of another service
    [InlineData("00")]
    public void Permanent_dtc_wrong_truncated_or_corrupt_response_is_invalid_and_carries_no_value(string hex)
    {
        var parsed = Obd2PermanentDtcs.ParseResponse(Convert.FromHexString(hex.Replace(" ", string.Empty)));

        Assert.Equal(OperationStatus.InvalidResponse, parsed.Status);
        Assert.Null(parsed.Value);
    }

    [Fact]
    public void Permanent_dtc_empty_response_is_invalid()
    {
        var parsed = Obd2PermanentDtcs.ParseResponse([]);

        Assert.Equal(OperationStatus.InvalidResponse, parsed.Status);
        Assert.Null(parsed.Value);
    }

    [Fact]
    public void Permanent_dtc_negative_response_is_unsupported_and_never_success()
    {
        var parsed = Obd2PermanentDtcs.ParseResponse([0x7F, 0x0A, 0x11]);

        Assert.Equal(OperationStatus.Unsupported, parsed.Status);
        Assert.Null(parsed.Value);
        Assert.Equal(ServiceResponse.NegativeResponseErrorCode, parsed.ErrorCode);
    }

    [Fact]
    public async Task Permanent_dtc_reader_sends_0A_and_returns_the_codes()
    {
        byte[]? seen = null;
        var (manager, _) = await ConnectAsync(request =>
        {
            seen = request;
            return [0x4A, 0x01, 0x01, 0x33];
        });
        await using var owner = manager;

        var result = await new PermanentDtcReader(manager).ReadAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.Equal(new[] { "P0133" }, result.Data);
        Assert.Equal(new byte[] { 0x0A }, seen);
    }

    [Fact]
    public async Task Permanent_dtc_reader_reports_unsupported_when_the_ecu_rejects_the_service()
    {
        var (manager, _) = await ConnectAsync(_ => [0x7F, 0x0A, 0x11]);
        await using var owner = manager;

        var result = await new PermanentDtcReader(manager).ReadAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Permanent_dtc_reader_reports_timeout_for_a_silent_ecu()
    {
        var (manager, adapter) = await ConnectAsync(options: Fast);
        await using var owner = manager;
        adapter.Fault = MockFault.NoResponse;

        var result = await new PermanentDtcReader(manager).ReadAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Permanent_dtc_reader_reports_cancelled_without_data()
    {
        var (manager, _) = await ConnectAsync(_ => [0x4A, 0x00]);
        await using var owner = manager;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await new PermanentDtcReader(manager).ReadAsync(DiagnosticService.Obd2EcuId, cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Permanent_dtc_reader_reports_not_connected_without_a_connection()
    {
        await using var manager = new VciConnectionManager(new MockVciAdapter());

        var result = await new PermanentDtcReader(manager).ReadAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.NotConnected, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Permanent_dtc_reader_refuses_an_ecu_the_adapter_cannot_address()
    {
        byte[]? seen = null;
        var (manager, _) = await ConnectAsync(request =>
        {
            seen = request;
            return [0x4A, 0x00];
        });
        await using var owner = manager;

        var result = await new PermanentDtcReader(manager).ReadAsync("can:7E9", None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("UnknownEcu", result.ErrorCode);
        Assert.Null(result.Data);
        Assert.Null(seen);
    }

    [Fact]
    public async Task Ecu_vin_reader_returns_the_vin_the_ecu_sent()
    {
        byte[]? seen = null;
        var (manager, _) = await ConnectAsync(request =>
        {
            seen = request;
            return VinResponse(TestVin);
        });
        await using var owner = manager;

        var result = await new EcuVinReader(manager).ReadAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(TestVin, result.Data);
        Assert.Equal(new byte[] { 0x09, 0x02 }, seen);
    }

    [Fact]
    public async Task Ecu_vin_reader_negative_response_is_never_success_and_does_not_echo_a_vin()
    {
        var (manager, _) = await ConnectAsync(_ => [0x7F, 0x09, 0x12]);
        await using var owner = manager;

        var result = await new EcuVinReader(manager).ReadAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Null(result.Data);
        Assert.DoesNotContain(TestVin, result.Message ?? string.Empty);
    }

    [Fact]
    public async Task Ecu_vin_reader_rejects_a_vin_with_invalid_characters_without_echoing_it()
    {
        var (manager, _) = await ConnectAsync(_ => VinResponse("1HGCM82633A00435!"));
        await using var owner = manager;

        var result = await new EcuVinReader(manager).ReadAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.InvalidResponse, result.Status);
        Assert.Null(result.Data);
        Assert.DoesNotContain("1HGCM8263", result.Message ?? string.Empty);
    }

    [Fact]
    public async Task Ecu_vin_reader_reports_timeout_for_a_silent_ecu()
    {
        var (manager, adapter) = await ConnectAsync(options: Fast);
        await using var owner = manager;
        adapter.Fault = MockFault.NoResponse;

        var result = await new EcuVinReader(manager).ReadAsync(DiagnosticService.Obd2EcuId, None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Ecu_vin_reader_refuses_an_ecu_the_adapter_cannot_address()
    {
        var (manager, _) = await ConnectAsync(_ => VinResponse(TestVin));
        await using var owner = manager;

        var result = await new EcuVinReader(manager).ReadAsync("can:18DAF110", None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("UnknownEcu", result.ErrorCode);
        Assert.Null(result.Data);
    }
}
