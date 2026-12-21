# Adapters.Vci

Real CAN access for the diagnostic stack.

The Core request guard includes the configured `DiagnosticOptions.ResponsePendingWait` (30 seconds by default) in addition to the request timeout, so an ECU's NRC `0x78` response-pending period is not cut off by the outer connection timeout.

- `SocketCanChannel` / `SocketCanProvider`: Linux SocketCAN (real `can0` or virtual `vcan0`). The bit rate is set by the system: `ip link set can0 type can bitrate 500000 && ip link set can0 up`.
- `J2534Provider` / `J2534CanChannel` (`J2534/`): Windows J2534 (PassThru) drivers. The provider lists the drivers registered in `HKLM\SOFTWARE\PassThruSupport.04.04`; the channel opens one, connects raw CAN (both identifier sizes when the driver allows it), polls `PassThruReadMsgs` on a reader thread and skips copies of transmitted frames. A device that disappears marks the link down (`ICanChannelLinkState`), so the connection supervisor can reconnect. `J2534DllApi` calls the driver DLL; most drivers are 32-bit, so the application has to run as a 32-bit process to load them. The bit rate is a setting (`J2534Options.BaudRate`, default 500000), never detected.
- `SlcanProvider` / `SlcanCanChannel`: serial SLCAN adapters, enumerated as `slcan:<port>` and opened at an explicit configured bitrate (default 500 kbit/s). Link loss is exposed through `ICanChannelLinkState`, so the existing supervisor can detect a hot-unplug. The source is labelled not verified on hardware; serial presence is not proof of a working CAN adapter.
- `AutoCanVciAdapter`: an `IVciAdapter` over every channel the providers list. It finds out whether the vehicle uses 11-bit or 29-bit identifiers, then addresses each ECU on its own (`IEcuAddressingAdapter`). DTC, live data, freeze frame, ECU information and multi-ECU scans of the Core run over it.
- `DefaultCanProviders.Create()`: SocketCAN, J2534 and SLCAN; the one that does not apply to the system lists nothing.
- `ICanChannelSourceProvider`: how a new hardware family is added. A vendor SDK implements it together with an `ICanChannel`; nothing else changes. SocketCAN, J2534 and SLCAN are registered.

What was tested: frame and message encoding, interface listing, detection and scanning over simulated channels, a fake J2534 driver wired to a simulated ECU through the Core, and real kernel I/O (`SocketCanKernelTests`, when `vcan0` exists; on GitHub Actions the test tries to create it with sudo). **Nothing here was tested with a real CAN interface, a real J2534 driver or a vehicle.**

Sources and unverified assumptions: [`SOURCES.md`](SOURCES.md).
