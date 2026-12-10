using System.Text;

namespace Adapters.Mock;

/// <summary>
/// SIMULATED test data. It does not describe any real vehicle, VIN, part or fault.
/// </summary>
/// <param name="Vin">Null simulates an ECU that does not provide a VIN.</param>
/// <param name="LiveData">Mode 01 PID to raw data bytes.</param>
/// <param name="StoredDtcs">Two-byte encoded codes.</param>
/// <param name="PendingDtcs">Null simulates an ECU that rejects the pending-DTC service.</param>
/// <param name="MonitorStatus">Raw bytes of mode 01 PID 01; null means the ECU does not report it.</param>
/// <param name="VehicleInfo">
/// Service 09 information type to the bytes after the type; null means that only the VIN is offered.
/// </param>
/// <param name="DataIdentifiers">UDS data identifiers (service 22); null means the ECU rejects the service.</param>
public sealed record SimulatedVehicle(
    string AdapterId,
    string DisplayName,
    string? Vin,
    IReadOnlyDictionary<byte, byte[]> LiveData,
    IReadOnlyList<ushort> StoredDtcs,
    IReadOnlyList<ushort>? PendingDtcs,
    byte[]? MonitorStatus = null,
    IReadOnlyDictionary<byte, byte[]>? VehicleInfo = null,
    IReadOnlyDictionary<ushort, byte[]>? DataIdentifiers = null);

public static class SimulatedVehicles
{
    public static SimulatedVehicle Sedan { get; } = new(
        "mock-sedan",
        "SIMULATED VCI - test sedan",
        "SMLTD0000TEST0001",
        new Dictionary<byte, byte[]>
        {
            [0x04] = [0x40],
            [0x05] = [0x7B],
            [0x0B] = [0x23],
            [0x0C] = [0x0C, 0x80],
            [0x0D] = [0x00],
            [0x0F] = [0x48],
            [0x11] = [0x26],
            [0x2F] = [0x99],
            [0x42] = [0x36, 0xB0],
        },
        [0x0100, 0x0300],
        [0x0171],
        // Light on, two confirmed codes, spark ignition, evaporative monitor incomplete.
        [0x82, 0x07, 0xE5, 0x04],
        new Dictionary<byte, byte[]>
        {
            [0x04] = OneItem("SIMULATED-CAL-01", 16),
            [0x0A] = OneItem("SIMULATED-ECU", 20),
        },
        new Dictionary<ushort, byte[]>
        {
            [0xF187] = Text("SIMULATED-PN-0001"),
            [0xF189] = Text("SIMULATED-SW-1.0"),
            [0xF18A] = Text("SIMULATED-SUPPLIER"),
            [0xF191] = Text("SIMULATED-HW-0001"),
        });

    public static SimulatedVehicle LimitedSupport { get; } = new(
        "mock-limited",
        "SIMULATED VCI - limited support vehicle",
        null,
        new Dictionary<byte, byte[]>
        {
            [0x05] = [0x50],
            [0x0C] = [0x0B, 0xB8],
        },
        [],
        null,
        VehicleInfo: new Dictionary<byte, byte[]>
        {
            [0x04] = OneItem("SIMULATED-CAL-02", 16),
        });

    public static IReadOnlyList<SimulatedVehicle> All { get; } = [Sedan, LimitedSupport];

    private static byte[] Text(string value) => Encoding.ASCII.GetBytes(value);

    // Item count 01, then the text right padded with 00 to the fixed item length.
    private static byte[] OneItem(string value, int length) => [0x01, .. Text(value.PadRight(length, '\0'))];
}
