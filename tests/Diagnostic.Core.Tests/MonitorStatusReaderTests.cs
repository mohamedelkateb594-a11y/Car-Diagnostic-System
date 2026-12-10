using Adapters.Mock;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: simulated vehicles only.</summary>
public class MonitorStatusReaderTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<MonitorStatusReader> ConnectAsync(VciConnectionManager connection, string adapterId)
    {
        var connect = await connection.ConnectAsync(adapterId, None);
        Assert.Equal(OperationStatus.Success, connect.Status);
        return new MonitorStatusReader(connection);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Simulated_sedan_reports_light_codes_and_monitors(bool overCan)
    {
        await using var connection = new VciConnectionManager(
            overCan ? SimulatedCanAdapter.Create(SimulatedVehicles.Sedan) : new MockVciAdapter());
        var reader = await ConnectAsync(connection, overCan ? "mock-sedan-can" : "mock-sedan");

        var result = await reader.ReadAsync(None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.NotNull(result.Data);
        Assert.True(result.Data.IsMilOn);
        Assert.Equal(SimulatedVehicles.Sedan.StoredDtcs.Count, result.Data.ConfirmedDtcCount);
        var incomplete = Assert.Single(result.Data.Monitors, m => m.IsComplete == false);
        Assert.Equal("Evaporative system", incomplete.Name);
    }

    [Fact]
    public async Task Unreported_monitor_status_is_unsupported_not_fake()
    {
        await using var mock = new MockDiagnosticService();
        var reader = await ConnectAsync(mock.Connection, "mock-limited");

        var result = await reader.ReadAsync(None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("ParameterUnavailable", result.ErrorCode);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Rejected_request_keeps_the_ecu_reply()
    {
        await using var mock = new MockDiagnosticService();
        mock.Adapter.ResponseOverride = request => request[1] == 0x01 ? [0x7F, 0x01, 0x31] : null;
        var reader = await ConnectAsync(mock.Connection, "mock-sedan");

        var result = await reader.ReadAsync(None);

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal("NegativeResponse", result.ErrorCode);
        Assert.Equal("7F 01 31", result.Message);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Without_a_connection_nothing_is_read()
    {
        await using var mock = new MockDiagnosticService();

        var result = await new MonitorStatusReader(mock.Connection).ReadAsync(None);

        Assert.Equal(OperationStatus.NotConnected, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Cancelled_read_is_reported_as_cancelled()
    {
        await using var mock = new MockDiagnosticService();
        var reader = await ConnectAsync(mock.Connection, "mock-sedan");

        var result = await reader.ReadAsync(new CancellationToken(true));

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Null(result.Data);
    }
}
