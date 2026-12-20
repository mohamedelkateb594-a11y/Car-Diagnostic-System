# OBD-II service 0A (permanent trouble codes): sources

Consulted 2026-12-20. Nothing here was verified against SAE J1979 or real hardware.

| Item | Source | Licence |
| --- | --- | --- |
| Service 0A exists and means "Permanent Diagnostic Trouble Codes (DTCs) (Cleared DTCs)" | [Wikipedia: OBD-II PIDs](https://en.wikipedia.org/wiki/OBD-II_PIDs); facts only, no text copied | CC BY-SA 4.0 |
| Service 0A is "Request Emission-Related Diagnostic Trouble Codes with Permanent Status" and exists in SAE J1979 only, not in the ISO-only list | [x-engineer: OBD diagnostic services](https://x-engineer.org/?p=2623); facts only | Licence not checked |
| A vehicle that does not offer 0A answers with negative response code 0x11 (service not supported) | [AndrOBD issue 257](https://www.github.com/fr3ts0n/AndrOBD/issues/257); one user report, facts only | Licence not checked |

## Verification status

| Item | As implemented | Status |
| --- | --- | --- |
| Request | `0A` | Matches the service number in all sources. Not J1979-verified. |
| Response layout | `4A` then the same body as `43` (count byte plus 2-byte codes on CAN, or pairs only) | **Assumed, not stated by any source consulted.** Reuses `Obd2Parser.ParseDtcs`. |
| Support | Many vehicles do not offer the service, especially older ones | Reported as `Unsupported`, never as an empty list. |

The service only reads. It cannot clear permanent codes, and this project offers no way to try.
