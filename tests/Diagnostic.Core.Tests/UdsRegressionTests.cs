using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: earlier UDS services keep working next to 19 01 on one CAN connection.</summary>
public class UdsRegressionTests
{
    private const string SedanId = "mock-sedan-can";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Count_read_by_identifier_and_dtc_list_work_on_one_connection()
    {
        await using var manager = new VciConnectionManager(
            SimulatedCanAdapter.Create(SimulatedVehicles.Sedan, SimulatedUdsData.Sample));
        await manager.ConnectAsync(SedanId, None);
        var reader = new UdsReader(manager);

        var count = await reader.CountDtcsByStatusMaskAsync(0xFF, None);
        var identifier = await reader.ReadDataByIdentifierAsync(0x1234, None);
        var list = await reader.ReadDtcsByStatusMaskAsync(0xFF, None);
        var again = await reader.CountDtcsByStatusMaskAsync(0x08, None);

        Assert.Equal(2, count.Data?.Count);
        Assert.Equal(OperationStatus.Success, identifier.Status);
        Assert.Equal(new byte[] { 0x53, 0x49, 0x4D }, identifier.Data);
        Assert.Equal(OperationStatus.Success, list.Status);
        Assert.Equal(2, list.Data?.Count);
        Assert.Equal(new byte[] { 0x08, 0x04 }, list.Data?.Select(d => d.StatusByte).ToArray());
        Assert.Equal(1, again.Data?.Count);
    }

    [Fact]
    public async Task Count_agrees_with_the_listed_codes_for_the_same_mask()
    {
        await using var manager = new VciConnectionManager(
            SimulatedCanAdapter.Create(SimulatedVehicles.Sedan, SimulatedUdsData.Sample));
        await manager.ConnectAsync(SedanId, None);
        var reader = new UdsReader(manager);

        var count = await reader.CountDtcsByStatusMaskAsync(0xFF, None);
        var list = await reader.ReadDtcsByStatusMaskAsync(0xFF, None);

        Assert.Equal(list.Data?.Count, count.Data?.Count);
    }

    [Fact]
    public async Task Unknown_identifier_is_rejected_by_the_ecu_and_not_returned_as_data()
    {
        await using var manager = new VciConnectionManager(
            SimulatedCanAdapter.Create(SimulatedVehicles.Sedan, SimulatedUdsData.Sample));
        await manager.ConnectAsync(SedanId, None);

        var result = await new UdsReader(manager).ReadDataByIdentifierAsync(0xFFFF, None);

        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public void Requests_keep_their_wire_format()
    {
        Assert.Equal(new byte[] { 0x19, 0x01, 0x08 }, UdsRequest.CountDtcsByStatusMask(0x08));
        Assert.Equal(new byte[] { 0x19, 0x02, 0xFF }, UdsRequest.ReadDtcsByStatusMask(0xFF));
        Assert.Equal(new byte[] { 0x22, 0x12, 0x34 }, UdsRequest.ReadDataByIdentifier(0x1234));
    }

    [Fact]
    public void Dtc_list_rejects_partial_records()
    {
        var parsed = UdsParser.ParseDtcsByStatusMask([0x59, 0x02, 0xFF, 0x01, 0x00, 0x00]);

        Assert.Equal(OperationStatus.InvalidResponse, parsed.Status);
        Assert.Null(parsed.Value);
    }

    [Fact]
    public void Dtc_status_bits_are_read_from_the_status_byte()
    {
        var parsed = UdsParser.ParseDtcsByStatusMask(
            [0x59, 0x02, 0xFF, 0x01, 0x00, 0x00, 0x0C]);

        var dtc = Assert.Single(parsed.Value!);
        Assert.True(dtc.IsPending);
        Assert.True(dtc.IsConfirmed);
    }
}
