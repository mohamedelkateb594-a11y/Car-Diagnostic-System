# Sources for the VCI layer (Developer A)

Nothing here was tested on a physical CAN device, a J2534 driver or a real vehicle.

## Linux SocketCAN

| Item | Source | Licence | Status |
| --- | --- | --- | --- |
| Raw CAN sockets: `socket(PF_CAN, SOCK_RAW, CAN_RAW)`, `ioctl(SIOCGIFINDEX)`, `bind` with `struct sockaddr_can`, `struct can_frame` is 16 bytes, own messages and error frames are not received by default, vcan is a virtual local CAN interface (consulted 2026-12-15) | [Linux kernel documentation: SocketCAN](https://docs.kernel.org/networking/can.html); facts only, no text or code copied | Kernel documentation, GPL-2.0 | Read |
| Numeric values (`PF_CAN` 29, `SOCK_RAW` 3, `CAN_RAW` 1, `SIOCGIFINDEX` 0x8933, the frame flag bits, `ARPHRD_CAN` 280) | Linux uapi headers. **Not on the page above and not re-read**; written from the headers as known. `SocketCanKernelTests` exercises socket, ioctl, bind, read and write against the kernel when a vcan interface exists | Header ABI facts only | Partly checked by tests |
| Padding byte and 11-bit / 29-bit OBD-II identifiers | See `../Diagnostic.Protocols/SOURCES.md` | | |

## J2534 (PassThru)

The SAE J2534-1 / J2534-2 text is sold by SAE and **was not read**. The values below were taken from two open
source bindings that agree with each other; facts only, no code copied. Anything not listed there is not used.

| Item | Source (consulted 2026-12-17) | Licence | Status |
| --- | --- | --- | --- |
| Protocol ids (`CAN` = 5, `ISO15765` = 6), flag values (`CAN_29BIT_ID` 0x100 for connect, tx and rx, `CAN_ID_BOTH` 0x800 connect flag, `TX_MSG_TYPE` rx status bit 0x1), filter type `PASS_FILTER` = 1, error codes 0 to 26 and their names, ioctl `CLEAR_RX_BUFFER` = 8, function signatures of `PassThruOpen/Close/Connect/Disconnect/ReadMsgs/WriteMsgs/StartMsgFilter/Ioctl/GetLastError`, `unsigned long` is 32 bit, `__stdcall` on Windows | [Qt SerialBus `j2534passthru.h`](https://codebrowser.dev/qt6/qtserialbus/src/plugins/canbus/passthrucan/j2534passthru.h.html) | Qt: GPL / LGPL / commercial (facts only) | Read |
| `PASSTHRU_MSG` layout: six 32-bit fields (protocol id, rx status, tx flags, timestamp, data size, extra data index) then 4128 data bytes, 4152 bytes, packed; CAN data field = identifier (4 bytes, high byte first) + payload, data size = payload + 4; driver list in `HKLM\SOFTWARE\PassThruSupport.04.04\<driver>` with the values `Name`, `Vendor`, `FunctionLibrary` | [docs.rs: crate `j2534`](https://docs.rs/j2534/latest/src/j2534/lib.rs.html) | The page does not show the crate's licence; facts only | Read |
| Export names `PassThruOpen`, `PassThruClose`, `PassThruConnect`, `PassThruDisconnect`, `PassThruReadMsgs`, `PassThruWriteMsgs`, `PassThruStartMsgFilter`, `PassThruIoctl`, `PassThruGetLastError` | The function names of the Qt wrapper above; the exact export spelling is **not confirmed by a driver** | | Unverified |

### Assumptions to confirm with a real J2534 device

- The drivers accept raw `CAN` (protocol 5) with `CAN_ID_BOTH`, pass-all filters with a zero mask, `ReadMsgs` with timeout 0 and `WriteMsgs` with a 50 ms timeout the way this code uses them. Many drivers differ.
- `PassThruGetLastError` takes a buffer of 256 bytes (the J2534 text says 80 characters in the version known to the authors; not confirmed).
- A driver DLL can be loaded with `NativeLibrary` in a process of the same bitness. Most drivers are 32-bit; a 64-bit application cannot load them.
- `PassThruOpen(NULL, ...)` opens the only or default device. Choosing one of several devices of the same driver is not supported yet.
- The bit rate is a setting (default 500000); it is not detected.
- A real driver may repeat transmitted frames with the loopback bit, or not at all.
