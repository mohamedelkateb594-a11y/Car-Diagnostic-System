using System.Text;
using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: discovery, then a read from the discovered ECU, against a simulated ECU.</summary>
public class EcuDiscoveryPathTests
{
    private const string Vin = "SMLTD0000TEST0001";
    private static readonly CancellationToken None = CancellationToken.None;

    private static byte[]? Respond(byte[] request) => request switch
    {
        [0x01, 0x00] => [0x41, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x09, 0x02] => [0x49, 0x02, 0x01, .. Encoding.ASCII.GetBytes(Vin)],
        _ => null,
    };

    [Fact]
    public async Task Discovered_ecu_can_be_read_over_iso_tp()
    {
        var ecu = new SimulatedCanEcu(0x7E0, 0x7E8, Respond);

        var found = await new Obd2CanEcuDiscovery(ecu).DiscoverAsync(TimeSpan.FromMilliseconds(300), None);

        Assert.Equal(OperationStatus.Success, found.Status);
        Assert.NotNull(found.Value);
        var address = Assert.Single(found.Value);
        var transport = new IsoTpTransport(ecu, address.ToIsoTpOptions());
        var response = await transport.ExchangeAsync(Obd2Request.Vin(), TimeSpan.FromSeconds(5), None);
        Assert.NotNull(response.Value);
        Assert.Equal(Vin, Obd2Parser.ParseVin(response.Value).Value);
    }

    [Fact]
    public async Task Ecu_outside_the_obd_range_ignores_the_functional_request()
    {
        var ecu = new SimulatedCanEcu(0x100, 0x200, Respond);

        var found = await new Obd2CanEcuDiscovery(ecu).DiscoverAsync(TimeSpan.FromMilliseconds(100), None);

        Assert.Equal(OperationStatus.Timeout, found.Status);
        Assert.Null(found.Value);
    }
}
