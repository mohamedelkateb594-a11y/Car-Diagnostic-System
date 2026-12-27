# Diagnostic Core (Developer A)

Diagnostic engine. **Only simulated data has been exercised. No real VCI or vehicle has been verified.** Everything is read-only except Clear DTC (`DtcClearer`), which needs an explicit confirmation.

## Run

```
dotnet build CarDiagnosticSystem.sln -c Release -warnaserror
dotnet test CarDiagnosticSystem.sln -c Release --no-build
dotnet run --project samples/Diagnostic.Sample -c Release
```

## Using it from the UI (answers issue #3)

- Mock services live in `src/Adapters.Mock`: `MockVciAdapter` and `MockDiagnosticService`.
- The composition root references `Adapters.Mock`. A consumer of the shared interfaces needs only these two objects:

```csharp
var mock = new MockDiagnosticService();
IVciAdapter adapter = mock.ManagedAdapter; // not mock.Adapter
IDiagnosticService diagnostics = mock;
```

- Always pass `ManagedAdapter` (`ManagedVciAdapter`) as the `IVciAdapter`. It shares one connection with the service. Connecting the raw `mock.Adapter` first makes `StartSessionAsync` fail with `AdapterBusy`.
- Flow: `DiscoverAsync`, `ConnectAsync(adapterId)`, `StartSessionAsync` with the same id, then reads. `DisconnectAsync` ends the session's connection; after reconnecting, start a new session.
- `ManagedVciAdapter.SendAsync` is refused (`RawAccessNotAllowed`). A failed discovery throws instead of returning an empty list.
- Live data: an empty parameter list reads every supported parameter.
- Every simulated result has `IsSimulated = true`, and simulated adapters say `SIMULATED` in `DisplayName`.
- Check `Status` before `Data`. `PartialSuccess` means `Data` is present but incomplete; see `Message`. Do not show it as a full success: an empty DTC list with `PartialSuccess` does not mean that there are no codes.
- Freeze frame: `Success` with `Data = null` means no stored frame. To simulate one, set `mock.Adapter.ResponseOverride = SimulatedFreezeFrame.Sample.Respond`.
- Clear DTC is not in the shared contract (`IDiagnosticService`). It is available as `DtcClearer` over the same `VciConnectionManager`; see "Clear DTC" below.

## Trouble code descriptions (optional)

The engine returns codes without descriptions. To add them, wrap any `IDiagnosticService`:

```csharp
using var file = File.OpenRead(pathToSeedData); // vehicle database data file, not part of this repository folder
IDiagnosticService described = new DtcDescribingDiagnosticService(diagnostics, JsonDtcDefinitionSource.Load(file));
```

- Only generic codes from sources marked `cross_checked` or `verified` are described. Others keep a null description.
- `DtcRecord.SourceId` holds the data source key. Check that source's licence before distributing the data.
- `IDtcDefinitionSource` is replaceable, for example by a database-backed implementation.

## Coverage

"Simulated" means tested with synthetic data only. Nothing is verified on real hardware.

| Function | Level | Notes |
| --- | --- | --- |
| Discovery, connect, disconnect | Simulated | One connection and one session at a time |
| OBD-II ECU discovery on 11-bit and 29-bit CAN | Simulated | `IDiagnosticService.DiscoverEcusAsync`, using the identifier size of the adapter's configuration. `DiscoveredEcu.IsReadable` is true when the adapter can address that ECU (the ISO-TP adapter can) |
| Reads from one discovered ECU | Simulated | Codes, live data, freeze frame and ECU information accept the id of a readable discovered ECU (for example `can:7E9` or `can:18DAF110`) next to the generic id `obd2`. Only the standard OBD-II ranges are addressable: 7E8 to 7EF (11 bit) and 18DAF1xx (29 bit). An id of the other identifier size is `UnknownEcu` |
| Multi-ECU scan (`FullScanAsync`) | Simulated | Reads the trouble codes of every discovered ECU one after the other. A silent ECU is `NoResponse`, one that rejects the requests is `Unsupported` or `Error`; neither stops the scan. Overall `PartialSuccess` when at least one ECU was read and another was not. Without discovery support, or when no ECU answers, the generic ECU `obd2` is scanned |
| ECU identification (`EcuIdentifier`) | Simulated | Discovery plus `ReadEcuInfoAsync` for each readable ECU, one status per ECU. No vehicle unit (engine, transmission, ...) is guessed from an address; only values the ECU sent are reported |
| VIN (service 09 PID 02) | Simulated | `ReadVehicleIdentityAsync` reads through the generic ECU id only |
| VIN from one ECU (`EcuVinReader`) | Simulated, 11-bit and 29-bit, several ECUs | `ReadAsync(ecuId, ct)` for `obd2` or a readable discovered ECU, including a multi-frame ISO-TP answer. An ECU without the VIN answers negatively, which is never success. The VIN is never copied into a message. Not part of `IDiagnosticService`. Printed per ECU by the console scanner |
| Stored and pending DTCs (services 03, 07) | Simulated | Descriptions only through `DtcDescribingDiagnosticService` |
| Permanent DTCs (service 0A) | Simulated, **layout unverified** | `PermanentDtcReader.ReadAsync(ecuId, ct)` for `obd2` or a readable discovered ECU. The `4A` layout is assumed to equal the `43` layout and was checked against no standard and no real ECU (see `../Diagnostic.Protocols/Obd2/SOURCES.md`). **Not shown by the console scanner or any UI**; do not present the result as reliable. An ECU without the service is `Unsupported`, never an empty list. Read-only; permanent codes cannot be cleared here |
| Clear DTC (service 04) | Scripted responses only | `DtcClearer.ClearAsync(confirmed, ct)`; nothing is sent unless `confirmed` is true; the simulated adapters do not implement it (they answer service-not-supported); response `44` follows only from the general request-plus-0x40 rule, no source gave the full response; see SOURCES.md |
| Live data (service 01) | Simulated | PIDs listed in `Obd2PidCatalog`, only when the ECU reports support |
| Freeze frame (service 02) | Simulated | Frame 0 only, same PID catalog |
| UDS 0x22 and 0x19/02 | Simulated | Raw reads through `UdsReader`; `ReadEcuInfoAsync` uses 0x22 |
| ECU information (UDS 0x22, service 09 PIDs 04 and 0A) | Simulated | `ReadEcuInfoAsync`; one status per field |
| CAN / ISO-TP | Simulated | `IsoTpVciAdapter` over `ICanChannel` |
| Response pending (0x78) | Simulated | CAN / ISO-TP path only; the final response must arrive within `DiagnosticOptions.RequestTimeout` plus the bounded pending wait |
| Check engine light and readiness monitors (service 01 PID 01) | Simulated | Through `MonitorStatusReader`; not part of `IDiagnosticService` |

## ECU addressing

- The adapter implements `IEcuAddressingAdapter` (`Adapters.Abstractions`): `CanAddress(ecuId)` and `SendToEcuAsync(ecuId, request, timeout, ct)`. Requests to one ECU use that ECU's physical request identifier and listen to its response identifier; padding and timeouts stay as configured.
- All requests, to the generic ECU or to a discovered one, go through `VciConnectionManager`, which allows one exchange at a time. Reads of several ECUs are therefore sequential, never overlapping.
- The supported-PID list is cached per ECU id, so two ECUs with different support are never mixed up.
- Not verified: that real ECUs answer on the physical identifiers derived this way, and that the discovery window is long enough on a real bus.

## Clear DTC

```csharp
var cleared = await new DtcClearer(connection).ClearAsync(confirmed: userConfirmed, cancellationToken);
```

- It sends OBD-II service `04`, which clears stored trouble codes and turns the check engine light off. It may also reset other stored values (freeze frame, readiness monitors); this was not verified.
- The UI must ask the user first and pass the answer as `confirmed`. With `false` nothing is sent and the result is `Failed` with `ErrorCode = ConfirmationRequired`.
- `Success` with `Data = true` only means that the ECU answered `44`. Read the codes again to see what was cleared; some codes are set again immediately.
- A negative response is never a success. The simulated adapters answer service-not-supported, so the UI shows `Unsupported` there, not a fake clear.
- Whether the ignition must be on and the engine off was not verified, so the layer does not check it.

## ECU information

```csharp
var info = await diagnostics.ReadEcuInfoAsync(sessionId, "obd2", cancellationToken);
```

| `EcuInfoField` | Requested with | Simulated sedan | Simulated limited vehicle |
| --- | --- | --- | --- |
| `PartNumber` | UDS `22 F187` | Value | Unsupported |
| `SoftwareVersion` | UDS `22 F189` | Value | Unsupported |
| `HardwareNumber` | UDS `22 F191` | Value | Unsupported |
| `Supplier` | UDS `22 F18A` | Value | Unsupported |
| `CalibrationId` | service `09 04` | Value | Value |
| `EcuName` | service `09 0A` | Value | Unsupported |

- Show each entry by its own `Status`. Show `Value` only when it is not null; never replace a missing value with a default.
- An ECU that only implements OBD-II cannot give a part number, software version, hardware number or supplier. Those need UDS service 22, and each identifier is optional.
- `PartialSuccess` on an entry means that data arrived but is not readable text; `RawValue` holds it in hex.
- `Data` is null only when no read was possible. Otherwise it is present even when the overall status is a failure.
- A silent ECU costs at most four request timeouts.
- The overall status rules are in `API_CONTRACTS.md`, section 4.

## Monitor status

```csharp
var status = await new MonitorStatusReader(mock.Connection).ReadAsync(cancellationToken); // after connecting
```

- It returns the light state, the number of confirmed emissions-related codes, the ignition type and the monitors.
- `IsComplete` is null for a monitor that is not available. Complete does not mean that a test passed.
- `MonitorStatusReader` is an addition outside the shared contracts.

## Console scanner

```
dotnet run --project tools/Diagnostic.Cli -- --simulate --pids --info --freeze --monitors --uds-dtcs --uds-count --uds-ping --did F187
```

Each optional read runs for every ECU that answered. It uses `ReadEcuInfoAsync`, `ReadFreezeFrameAsync`, `MonitorStatusReader` and `UdsEcuReader` (read-only UDS for one ECU). That real ECUs answer UDS on the OBD-II request identifiers is not verified. All values from `--simulate` are made up. A failed optional read does not change the exit code.

`--bitrate 500|250` (default 500) goes to J2534 and SLCAN; with a `socketcan:` device it is refused. Unknown, repeated or incomplete options print the usage, exit code 1. The scanner does not send `10 01` (it can end a session the ECU is in) and does not add DTC descriptions (no definition source).

## Permanent DTCs and VIN of one ECU

```csharp
var permanent = await new PermanentDtcReader(connection).ReadAsync(ecuId, cancellationToken); // ecuId: "obd2" or "can:7E9"; layout UNVERIFIED
var vin = await new EcuVinReader(connection).ReadAsync(ecuId, cancellationToken);
```

- Both accept `obd2` or the id of a readable discovered ECU; any other id is `Unsupported` with `ErrorCode = UnknownEcu` and nothing is sent.
- Many vehicles do not offer service 0A, and not every ECU holds the VIN. A negative response is never success and the original bytes stay in `Message` (except for the VIN, which is never echoed).
- The permanent-code read stays out of the console scanner and the UI until the `4A` layout is verified.
- Both classes are additions outside the shared contracts.

## Clear DTC audit

```csharp
var log = new FileServiceAuditLog(path);            // JSON lines; without it the entries stay in memory only
var clearer = new DtcClearer(connection, log);
var content = log.Read();
var report = ServiceAuditReport.Format(content.Entries, content.DamagedLines);
```

- Recorded: refusal without confirmation, the request before it is sent, and the result. No VIN, codes or user data.
- If the request cannot be recorded, nothing is sent (`ErrorCode = AuditUnavailable`). If only the result cannot be recorded, the ECU's answer is kept and `Message` says so.
- `Timeout`, `Cancelled`, `TransportError`, `InvalidResponse` or a missing result are reported as unknown: the vehicle may have changed.
- Console: `dotnet run --project tools/Diagnostic.Cli -- clear-dtc --device <id> --audit audit.jsonl --confirm` and `-- audit-report audit.jsonl`. Without `--confirm` no adapter is opened and the refusal is recorded. `--simulate` rejects the clear.
- The desktop app uses the in-memory default; it does not save the log or show the report yet.

## Service function preconditions

| Function | Applies to | Enforced before sending | Not verified |
| --- | --- | --- | --- |
| Clear DTC (OBD-II 04) | An ECU that answers service 04; `Unsupported` otherwise | Explicit confirmation; the request is recorded; the ECU does not report a speed above 0 (`SafetyPreconditionFailed`, `VehicleMoving`) | Engine off / ignition state; which stored values are reset; behavior on a real vehicle |

A speed that cannot be read (not supported, rejected, no answer) does not block the clear; a lost connection does. No other function that changes the vehicle is implemented.

## Not supported

Tested real VCI hardware (the SocketCAN, J2534 and SLCAN paths have never run against a device or vehicle), automatic bit-rate detection (the console scanner takes `--bitrate`; the desktop app uses 500 kbit/s), non-CAN protocols' multi-message responses, UDS sessions and security access, UDS Clear Diagnostic Information (0x14), active tests, coding, programming. Addressing a CAN ECU outside the standard OBD-II identifier ranges is not implemented either.

## Temporary decisions (pending contract approval, PR #1)

- A negative ECU response is never a success: `ErrorCode = NegativeResponse`, `Message` holds the raw bytes.
- The generic ECU id is `obd2`.
- An empty live-data parameter list means all supported parameters.
- `VciConnectionManager`, `ManagedVciAdapter`, `EndSessionAsync`, `GetSupportedParametersAsync`, `UdsReader`, `DtcClearer`, `ICanChannel`, `IDtcDefinitionSource`, `DtcDescribingDiagnosticService`, `IEcuAddressingAdapter`, `EcuIdentifier`, `PermanentDtcReader` and `EcuVinReader` are additions outside the shared contracts.

Definition sources and licences: [`../Diagnostic.Protocols/SOURCES.md`](../Diagnostic.Protocols/SOURCES.md) and, for service 0A, [`../Diagnostic.Protocols/Obd2/SOURCES.md`](../Diagnostic.Protocols/Obd2/SOURCES.md).
