using Adapters.Mock;
using Adapters.Vci;
using Adapters.Vci.Simulated;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: UDS 19 01 against the simulated CAN ECU.</summary>
public class UdsDtcCountTests
{
    private const string SedanId = "mock-sedan-can";
    private static readonly CancellationToken None = CancellationToken.None;

    [Theory]
    [InlineData(0xFF, 2)]
    [InlineData(0x08, 1)]
    [InlineData(0x01, 0)]
    public async Task Count_matches_the_status_mask(int mask, int expected)
    {
        await using var manager = new VciConnectionManager(
            SimulatedCanAdapter.Create(SimulatedVehicles.Sedan, SimulatedUdsData.Sample));
        await manager.ConnectAsync(SedanId, None);

        var result = await new UdsReader(manager).CountDtcsByStatusMaskAsync((byte)mask, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.Equal(new UdsDtcCount(0xFF, 0x01, expected), result.Data);
    }

    [Fact]
    public async Task The_mock_vci_vehicle_answers_19_01_with_six_bytes_that_agree_with_its_19_02_list()
    {
        await using var manager = new VciConnectionManager(
            new AutoCanVciAdapter([new MockCanProvider()], TimeSpan.FromMilliseconds(200)));
        await manager.ConnectAsync("mock:vehicle", None);
        var reader = new UdsEcuReader(manager);

        var count = await reader.CountDtcsByStatusMaskAsync("can:7E8", 0x0C, None);
        var list = await reader.ReadDtcsByStatusMaskAsync("can:7E8", 0x0C, None);

        // The parser accepts exactly 6 bytes, so Success also pins the length of the simulated answer.
        Assert.Equal(OperationStatus.Success, count.Status);
        Assert.Equal(new UdsDtcCount(0xFF, 0x01, 1), count.Data);
        Assert.NotNull(list.Data);
        Assert.Equal(count.Data!.Count, list.Data.Count);
    }

    [Fact]
    public void Count_uses_two_bytes()
    {
        var parsed = UdsParser.ParseDtcCountByStatusMask([0x59, 0x01, 0xFF, 0x01, 0x01, 0x02]);

        Assert.Equal(258, parsed.Value?.Count);
    }

    [Fact]
    public void Suppress_bit_echo_in_the_sub_function_is_ignored()
    {
        var parsed = UdsParser.ParseDtcCountByStatusMask([0x59, 0x81, 0xFF, 0x01, 0x00, 0x03]);

        Assert.Equal(3, parsed.Value?.Count);
    }

    [Theory]
    [InlineData("5901FF0100")]
    [InlineData("5901FF01000100")]
    [InlineData("5902FF010001")]
    public void Malformed_response_is_rejected_without_data(string hex)
    {
        var parsed = UdsParser.ParseDtcCountByStatusMask(Convert.FromHexString(hex));

        Assert.Equal(OperationStatus.InvalidResponse, parsed.Status);
        Assert.Null(parsed.Value);
    }

    [Fact]
    public void Negative_response_is_not_a_count()
    {
        var parsed = UdsParser.ParseDtcCountByStatusMask([0x7F, 0x19, 0x31]);

        Assert.NotEqual(OperationStatus.Success, parsed.Status);
        Assert.Null(parsed.Value);
    }
}
