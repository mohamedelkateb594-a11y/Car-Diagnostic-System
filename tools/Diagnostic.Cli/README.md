# Console scanner

Read-only. Lists every ECU with its own trouble codes and live data.

```
dotnet run --project tools/Diagnostic.Cli -- --simulate
dotnet run --project tools/Diagnostic.Cli -- --ports
dotnet run --project tools/Diagnostic.Cli -- --port COM5 --bitrate 500 --watch
```

Needs an SLCAN serial CAN adapter wired to the vehicle's CAN pins. ELM327 adapters do not speak SLCAN. **Not tested with a real adapter or vehicle.**
