# VCI connection layer (Developer A)

One place where real diagnostic interfaces (VCI) plug in, for any maker. **No physical device or vehicle has been used to test this layer.**

```
DiagnosticService --> VciConnectionManager --> VciDeviceRouter --> IVciProvider (one per family of devices)
                                                                      |-- SocketCanProvider  -> SocketCanChannel (Linux kernel CAN)
                                                                      |-- (J2534, vendor SDKs: not implemented yet)
```

- `IVciProvider` finds devices (`VciDeviceDescriptor`) and builds an `IVciAdapter` for one of them.
- `VciDeviceRouter` is the single `IVciAdapter` that the Core sees. Discovery lists the devices of all providers (a failing provider is recorded in `LastProviderFailures` and does not hide the others). Connecting builds the chosen device's adapter; ECU discovery and per-ECU addressing are passed on, so `DiscoverEcusAsync`, `FullScanAsync` and the per-ECU reads (codes, live data, freeze frame, ECU information) work over any provider whose adapter supports them.
- A device that delivers raw CAN frames only needs an `ICanChannel`: `CanVciAdapter.Create` adds ISO-TP, ECU discovery and addressing. A device that does its own protocol (for example a text-command adapter) implements `IVciAdapter` (and the two optional ECU interfaces) itself.
- `VciVerificationLevel` controls the labels: `Simulated` (no vehicle bus: results say `IsSimulated`, the name says SIMULATED), `Unverified` (a real device never tested here: the name says so), `VerifiedOnHardware` (only with a written hardware test record).

## Use

```csharp
await using var router = VciProviders.CreateDefaultRouter(new VciConnectionSettings { ExtendedIds = false });
await using var manager = new VciConnectionManager(router);
var service = new DiagnosticService(manager);
var adapters = await manager.DiscoverAsync(ct);                // for example socketcan:can0
var session = await service.StartSessionAsync(adapters.Data![0].AdapterId, null, ct);
var scan = await service.FullScanAsync(session.Data!.SessionId, ct);
```

## SocketCAN (Linux)

The system sets up the interface and the bit rate; this layer does not (it would need privileges):

```
sudo ip link set can0 up type can bitrate 500000      # physical device
sudo ip link add dev vcan0 type vcan && sudo ip link set up vcan0   # virtual, for development
```

Any adapter with a Linux CAN driver appears as an interface; the driver name is shown as the model and no maker is guessed.

## What is not here

- Windows and macOS device access. The desktop application targets Windows, so a **J2534 (PassThru) provider and vendor SDK providers** are the next providers to add behind `IVciProvider`; they need a real device, its driver and the J2534 text to be verified first.
- Setting the bit rate, automatic 11/29-bit detection, CAN FD, and anything that changes the vehicle.
- Any claim of a working real device. Only a virtual CAN interface is exercised, in CI.

Sources and assumptions: [`SOURCES.md`](SOURCES.md).
