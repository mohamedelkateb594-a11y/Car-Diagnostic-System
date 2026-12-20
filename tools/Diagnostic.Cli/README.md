# Console scanner

Read-only. Reads the VIN, finds the ECUs, and prints each ECU's trouble codes and live data on its own. It never clears codes and never writes. It uses the same VCI layer as the desktop app: SocketCAN (Linux), J2534 (Windows) and SLCAN serial adapters, plus the SIMULATED Mock VCI.

```
dotnet run --project tools/Diagnostic.Cli -- --list
dotnet run --project tools/Diagnostic.Cli -- --mock
dotnet run --project tools/Diagnostic.Cli -- --device slcan:COM5 --bitrate 500 --watch
```

`--bitrate` only applies to SLCAN (default 500 kbit/s, never guessed: a wrong rate can disturb the vehicle bus). SocketCAN takes its bit rate from the system, J2534 from its own setting.

Exit codes: 0 done, 1 wrong arguments, 2 the vehicle could not be read.

**Not tested with a real adapter or vehicle.** Run it first with `--mock` to see the output format.
