# SLCAN adapter

`ICanChannel` for serial CAN adapters that speak the Lawicel ASCII protocol (SLCAN). **Not tested with a real adapter or vehicle.**

| Used | Meaning |
| --- | --- |
| `C` | close the CAN channel |
| `S5`, `S6` | 250 and 500 kbit/s |
| `O` | open the CAN channel |
| `tiiildd..` | 11-bit data frame |
| `Tiiiiiiiildd..` | 29-bit data frame |
| CR / BEL | end of line / command rejected |

Acknowledgements are not required, because some firmware sends none.

Sources (facts only, no code copied): https://github.com/mac-can/SLCAN and https://github.com/orenergy/arduino-canbus-monitor (consulted 2026-12-15).

A wrong bit rate can disturb the vehicle bus, so the bit rate is never guessed: it defaults to 500 kbit/s.
