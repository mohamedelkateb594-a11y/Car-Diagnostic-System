# Adapters.Vci

Real CAN access for the diagnostic stack.

The Core request guard includes the configured `DiagnosticOptions.ResponsePendingWait` (30 seconds by default) in addition to the request timeout, so an ECU's NRC `0x78` response-pending period is not cut off by the outer connection timeout.

- `SocketCanChannel` / `SocketCanProvider`: Linux SocketCAN (real `can0` or virtual `vcan0`). The bit rate is set by the system: `ip link set can0 type can bitrate 500000 && ip link set can0 up`.
- `AutoCanVciAdapter`: an `IVciAdapter` over every channel the providers list. It finds out whether the vehicle uses 11-bit or 29-bit identifiers, then addresses each ECU on its own (`IEcuAddressingAdapter`).
- `ICanChannelSourceProvider`: how a new hardware family is added. A J2534 driver or a vendor SDK implements it together with an `ICanChannel`; nothing else changes. **Not implemented yet.**

What was tested: frame encoding, interface listing, detection and scanning over simulated channels. Real kernel I/O is tested by `SocketCanKernelTests` when `vcan0` exists (on GitHub Actions the test tries to create it with sudo). **Nothing here was tested with a real CAN interface or vehicle.**
