using Adapters.Mock;
using Diagnostic.Protocols;

namespace Adapters.Vci.Simulated;

/// <summary>
/// SIMULATION, for testing the whole stack without a device. Offers three simulated VCI devices, all named
/// SIMULATED, that go through the same code as a real one (detection, ISO-TP, per-ECU addressing):
/// a vehicle with three ECUs (7E8 with PIDs and a code, 7E9 with a code, 7EA answers discovery only),
/// a vehicle whose link drops after a while (to test reconnecting), and a device with no vehicle behind it.
/// All values are made up.
/// </summary>
public sealed class MockCanProvider(TimeSpan? fragileLifetime = null) : ICanChannelSourceProvider
{
    private static readonly TimeSpan DefaultFragileLifetime = TimeSpan.FromSeconds(20);
    private SimulatedMultiEcuBus? _active;

    public string Name => "Mock VCI";

    public IReadOnlyList<CanChannelSource> Enumerate()
    {
        var lifetime = fragileLifetime ?? DefaultFragileLifetime;
        return
        [
            new CanChannelSource(
                "mock:vehicle",
                "SIMULATED Mock VCI - 3 ECUs, one of them silent",
                () => Track(Vehicle()),
                true),
            new CanChannelSource(
                "mock:fragile",
                $"SIMULATED Mock VCI - link drops after {lifetime.TotalSeconds:0.##} s (reconnect test)",
                () => Fragile(lifetime),
                true),
            new CanChannelSource(
                "mock:empty",
                "SIMULATED Mock VCI - no vehicle connected",
                () => Track(new SimulatedMultiEcuBus([])),
                true),
        ];
    }

    /// <summary>Ends the link of the simulated device that was opened last. False when there is none to end.</summary>
    public bool UnplugActive()
    {
        var bus = Volatile.Read(ref _active);
        if (bus is null || !bus.IsLinkUp)
        {
            return false;
        }

        bus.Unplug();
        return true;
    }

    private static SimulatedMultiEcuBus Vehicle() => new(
    [
        new SimulatedCanEcu(0x7E0, 0x7E8, Engine),
        new SimulatedCanEcu(0x7E1, 0x7E9, Transmission),
        new SimulatedCanEcu(0x7E2, 0x7EA, Silent),
    ]);

    // PIDs 01, 04, 05, 0C and 0D are supported. The engine speed moves between 900 and 1199 rpm.
    private static byte[]? Engine(byte[] request)
    {
        var rpm = (ushort)((900 + (Environment.TickCount64 / 20 % 300)) * 4);
        return request switch
        {
            [0x01, 0x00] => [0x41, 0x00, 0x98, 0x18, 0x00, 0x00],
            [0x01, 0x01] => [0x41, 0x01, 0x81, 0x07, 0x65, 0x04],
            [0x01, 0x04] => [0x41, 0x04, 0x66],
            [0x01, 0x05] => [0x41, 0x05, 0x7D],
            [0x01, 0x0C] => [0x41, 0x0C, (byte)(rpm >> 8), (byte)rpm],
            [0x01, 0x0D] => [0x41, 0x0D, 0x00],
            [0x04] => [0x7F, 0x04, 0x11], // The simulated vehicle cannot be cleared: rejected, never a fake success.
            [0x03] => [0x43, 0x01, 0x01, 0x33],
            [0x07] => [0x47, 0x00],
            [0x09, 0x02] => [0x49, 0x02, 0x01, .. "TESTVEH0123456789"u8],

            // Freeze frame 0, stored for P0133.
            [0x02, 0x02, 0x00] => [0x42, 0x02, 0x00, 0x01, 0x33],
            [0x02, 0x04, 0x00] => [0x42, 0x04, 0x00, 0x80],
            [0x02, 0x05, 0x00] => [0x42, 0x05, 0x00, 0x7B],
            [0x02, 0x0C, 0x00] => [0x42, 0x0C, 0x00, 0x1F, 0x40],
            [0x02, 0x0D, 0x00] => [0x42, 0x0D, 0x00, 0x32],

            // UDS reads. Identifiers that are not listed are rejected, not left unanswered.
            [0x19, 0x01, _] => [0x59, 0x01, 0xFF, 0x01, 0x00, 0x01],
            [0x19, 0x02, _] => [0x59, 0x02, 0xFF, 0x01, 0x33, 0x00, 0x08],
            [0x3E, 0x00] => [0x7E, 0x00],
            [0x22, 0xF1, 0x87] => [0x62, 0xF1, 0x87, .. "SIM-PART-001"u8],
            [0x22, 0xF1, 0x89] => [0x62, 0xF1, 0x89, .. "SIM-SW-1.0"u8],
            [0x22, ..] => [0x7F, 0x22, 0x31],
            [0x09, ..] => [0x7F, 0x09, 0x12],
            _ => null,
        };
    }

    private static byte[]? Transmission(byte[] request) => request switch
    {
        [0x01, 0x00] => [0x41, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x03] => [0x43, 0x01, 0x07, 0x00],
        [0x07] => [0x47, 0x00],
        [0x19, ..] => [0x7F, 0x19, 0x11],
        [0x3E, ..] => [0x7F, 0x3E, 0x11],
        [0x22, ..] => [0x7F, 0x22, 0x11],
        [0x09, ..] => [0x7F, 0x09, 0x11],
        _ => null,
    };

    // Answers discovery, then nothing: it shows how a silent ECU is handled.
    private static byte[]? Silent(byte[] request) =>
        request is [0x01, 0x00] ? [0x41, 0x00, 0x00, 0x00, 0x00, 0x00] : null;

    private SimulatedMultiEcuBus Track(SimulatedMultiEcuBus bus)
    {
        Volatile.Write(ref _active, bus);
        return bus;
    }

    private SimulatedMultiEcuBus Fragile(TimeSpan lifetime)
    {
        var bus = Track(Vehicle());
        _ = Task.Delay(lifetime).ContinueWith(_ => bus.Unplug(), TaskScheduler.Default);
        return bus;
    }
}
