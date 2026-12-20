# Console scanner

Read-only. Lists every ECU with its own trouble codes and live data. It uses the same VCI providers as the desktop app, so every device family listed by `--devices` can be scanned.

```
dotnet run --project tools/Diagnostic.Cli -- --devices
dotnet run --project tools/Diagnostic.Cli -- --simulate
dotnet run --project tools/Diagnostic.Cli -- --port COM5 --bitrate 500 --watch
dotnet run --project tools/Diagnostic.Cli -- --device can0
```

- `--devices`: SocketCAN interfaces, J2534 drivers, SLCAN USB-serial ports and the SIMULATED Mock VCI devices.
- `--simulate`: the SIMULATED Mock VCI vehicle (3 ECUs, one silent). Made-up data.
- `--port <name>`: an SLCAN serial adapter. Only USB-serial names are opened (`COM<n>`, `ttyUSB<n>`, `ttyACM<n>`, `cu.usbmodem*`, `cu.usbserial*`).
- `--device <id>`: any id printed by `--devices`.
- Exit code: 0 done, 1 wrong arguments, 2 the vehicle could not be read.
- A VIN is printed per ECU only when that ECU sends one.
- Permanent trouble codes (service 0A) are not shown: the layout of the answer is not verified against a standard or a real vehicle (see `src/Diagnostic.Protocols/Obd2/SOURCES.md`).
- The diagnostic session is always closed, also when the scan fails, is cancelled or stops early (`CliSessionTests`).

SLCAN needs a serial CAN adapter wired to the vehicle's CAN pins; ELM327 adapters do not speak SLCAN. **Not tested with a real adapter, J2534 driver or vehicle.**
