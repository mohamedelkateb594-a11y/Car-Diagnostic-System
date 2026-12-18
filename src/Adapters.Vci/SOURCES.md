# Sources for the VCI connection layer (Developer A)

Nothing here was tested on a physical CAN device or a real vehicle.

| Item | Source | Licence | Status |
| --- | --- | --- | --- |
| Raw CAN sockets: `socket(PF_CAN, SOCK_RAW, CAN_RAW)`, `ioctl(SIOCGIFINDEX)` with `struct ifreq`, `bind` with `struct sockaddr_can` (family, `can_ifindex`, union), `struct can_frame` is 16 bytes (`can_id`, `len`, `__pad`, `__res0`, `len8_dlc`, `data[8]`), own messages and error frames are not received by default, vcan is a virtual local CAN interface created with `ip link add type vcan` (consulted 2026-12-15) | [Linux kernel documentation: SocketCAN](https://docs.kernel.org/networking/can.html); facts only, no text or code copied | Kernel documentation, GPL-2.0 | Read |
| Numeric values: `PF_CAN` 29, `SOCK_RAW` 3, `CAN_RAW` 1, `SIOCGIFINDEX` 0x8933, `CAN_EFF_FLAG` 0x80000000, `CAN_RTR_FLAG` 0x40000000, `CAN_ERR_FLAG` 0x20000000, `CAN_SFF_MASK` 0x7FF, `CAN_EFF_MASK` 0x1FFFFFFF, `ARPHRD_CAN` 280 (value of `/sys/class/net/<name>/type`), `IFF_UP` 0x1, `struct ifreq` 40 bytes with the index at offset 16, `struct sockaddr_can` 24 bytes with the index at offset 4 | Linux uapi headers (`linux/can.h`, `linux/if_arp.h`, `net/if.h`). **Not on the documentation page above and not re-read in this session**; they are written from the headers as known. The virtual-interface tests in CI exercise socket, ioctl, bind, read and write against the real kernel, so wrong values for those would fail there; the `ARPHRD_CAN` and flag values are checked there only through discovering the vcan interface | Header ABI facts only | Partly checked by tests |
| Padding byte and 11-bit / 29-bit OBD-II identifiers | See `../Diagnostic.Protocols/SOURCES.md` | | |

## Assumptions to confirm on real hardware

- A physical SocketCAN interface behaves like vcan for this layer (same frame format, same poll/read behaviour). Not tested.
- Interface type 280 and the `flags` file identify CAN interfaces and their state on every Linux kernel in use.
- The C library name `libc.so.6` (glibc) or `libc` (others) can be loaded by the .NET runtime on the target system.
- A device name from the kernel driver (`device/driver`) is shown as the model. No vendor name is derived from it.
