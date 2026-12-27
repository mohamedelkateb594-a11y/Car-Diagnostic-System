# OBD-II service 0A (permanent trouble codes): sources

Consulted 2026-12-20. **The layout of the `4A` answer is NOT verified** against a standard or a real ECU. Because of that, the console scanner and any UI do not show permanent codes; only `PermanentDtcReader` in Diagnostic.Core offers the read, for tests and for later wiring once this is settled.

| Item | Source | Licence |
| --- | --- | --- |
| Service 0A exists and means "Permanent Diagnostic Trouble Codes (DTCs) (Cleared DTCs)" | [Wikipedia: OBD-II PIDs](https://en.wikipedia.org/wiki/OBD-II_PIDs); facts only, no text copied | CC BY-SA 4.0 |
| Service 0A is "Request Emission-Related Diagnostic Trouble Codes with Permanent Status" and exists in SAE J1979 only, not in the ISO-only list | [x-engineer: OBD diagnostic services](https://x-engineer.org/?p=2623); facts only | Licence not checked |
| A vehicle that does not offer 0A answers with negative response code 0x11 (service not supported) | [AndrOBD issue 257](https://www.github.com/fr3ts0n/AndrOBD/issues/257); one user report, facts only | Licence not checked |
| ISO 15031-5:2011 has a section 8.10 "Service 0x0A, request emission-related diagnostic trouble codes with permanent status"; its body was NOT readable (the public preview shows the table of contents only, and the publisher site disallows automated access) | [SIS preview of ISO 15031-5:2011](https://www.sis.se/api/document/preview/913245/); table of contents only | ISO copyright; nothing copied |
| Secondary, non-normative statement: the answer is `4A`, a count byte, then 2 bytes per code, "same wire format as service 0x03" | [I CAN Hack: OBD-II knowledge base](https://icanhack.nl/knowledge-base/diagnostics/obd-ii/); facts only | Licence not checked |

## Verification status

| Item | As implemented | Status |
| --- | --- | --- |
| Request | `0A` | Matches the service number in all sources. Not J1979-verified. |
| Response layout | `4A`, a count byte, then exactly that many 2-byte codes (CAN only); anything else is invalid | **Unverified.** Only a secondary, non-normative source states it, and the normative text (ISO 15031-5 section 8.10, SAE J1979) was not read. Deliberately stricter than the service 03 parser. |
| Support | Many vehicles do not offer the service, especially older ones | Reported as `Unsupported`, never as an empty list. |

Searched again on 2026-12-23: no normative text and no recorded `4A` answer was found (a tool manual by Snap-on names service 0A but gives no byte layout; a public sample of SAE J1979 could not be retrieved). Permanent codes therefore stay hidden.

## What would settle it

One of: the body of ISO 15031-5 section 8.10 or the matching part of SAE J1979, or a recorded `4A` answer from a real vehicle. Until then the results of `PermanentDtcReader` must not be presented to a user as reliable.

The service only reads. It cannot clear permanent codes, and this project offers no way to try.
