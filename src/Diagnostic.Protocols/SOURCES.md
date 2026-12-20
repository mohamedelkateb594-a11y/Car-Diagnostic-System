# Protocol definition sources and licences

Consulted 2026-11-27, 2026-11-28, 2026-11-30, 2026-12-11, 2026-12-12, 2026-12-13 and 2026-12-14. Nothing here has been verified against real hardware. Only the 29-bit identifiers were checked against a standard text (an old edition, see below). Of the UDS `59 01` response, only three DTC format identifier values were checked against a standards-body document (AUTOSAR, not ISO); see "Verification status of UDS `59 01`" below. For `10 01` nothing was checked against ISO 14229-1; see "Verification status of UDS `10 01`".

| Items | Source | Licence |
| --- | --- | --- |
| OBD-II mode 01 PIDs, names, units, formulas, support bitmap, DTC two-byte encoding, VIN field length | [Wikipedia: OBD-II PIDs](https://en.wikipedia.org/wiki/OBD-II_PIDs) | CC BY-SA 4.0 ([licence](https://creativecommons.org/licenses/by-sa/4.0/); [Wikipedia move to 4.0](https://creativecommons.org/2023/06/29/wikipedia-moves-to-cc-4-0-licenses/)) |
| Mode 01 PID 01: light state bit, confirmed code count, ignition type bit, monitor availability and completeness bits (consulted 2026-11-30) | [Wikipedia: OBD-II PIDs](https://en.wikipedia.org/wiki/OBD-II_PIDs) | CC BY-SA 4.0 |
| Service 02 uses the service 01 PIDs; PID 02 is the trigger DTC, zero means no frame | [Wikipedia: OBD-II PIDs](https://en.wikipedia.org/wiki/OBD-II_PIDs) | CC BY-SA 4.0 |
| Service 04 (clear diagnostic trouble codes and stored values): the service exists, takes no PID, "clears all stored trouble codes and turns the MIL off"; related PIDs 01, 30, 31 and 4E report values "since codes cleared" (consulted 2026-12-14; the page gives NO request or response example for service 04) | [Wikipedia: OBD-II PIDs](https://en.wikipedia.org/wiki/OBD-II_PIDs) | CC BY-SA 4.0 |
| Service 02 request `02 PID frame` and response `42 PID frame data`, two byte examples | [AOSP Obd2CommandTest.java](https://android.googlesource.com/platform/packages/services/Car/+/master/tests/obd2_test/src/com/android/car/obd2/test/Obd2CommandTest.java), Copyright 2017 The Android Open Source Project; no code copied | Apache-2.0 |
| Service 09: PID 00 support bitmap, PID 04 calibration ID (16-byte ASCII items, unused bytes 00), PID 0A ECU name (20 ASCII bytes, right padded with 00) (consulted 2026-12-01) | [Wikipedia: OBD-II PIDs](https://en.wikipedia.org/wiki/OBD-II_PIDs) | CC BY-SA 4.0 |
| UDS data identifiers F187 (spare part number), F189 (software version number), F18A (system supplier identifier), F191 (hardware number) (consulted 2026-12-01) | [udsoncan data identifier list](https://udsoncan.readthedocs.io/en/v1.20.1/_modules/udsoncan/common/dids.html) by pylessard; no code copied | MIT |
| ISO-TP frame types, PCI layout, flow status, block size, STmin | [Wikipedia: ISO 15765-2](https://en.wikipedia.org/wiki/ISO_15765-2) (cross-checked with the [Linux kernel ISO-TP documentation](https://docs.kernel.org/7.2/networking/iso15765-2.html), facts only) | CC BY-SA 4.0 |
| UDS service identifiers 0x19/0x22, negative response format | [Wikipedia: Unified Diagnostic Services](https://en.wikipedia.org/wiki/Unified_Diagnostic_Services) | CC BY-SA 4.0 |
| Response code values, sub-function 0x02, DTC status bits and DTC bit layout | [udsoncan](https://pypi.org/project/udsoncan/) ([docs](https://udsoncan.readthedocs.io/)) by pylessard; no code copied | MIT |
| Sub-function 0x01 (reportNumberOfDTCByStatusMask) of service 0x19 (consulted 2026-12-11) | [pyudskit: DTC management](https://pyudskit.readthedocs.io/en/latest/services/dtc-management/); value used as a fact, no code copied | Licence not checked |
| `59 01` response fields: availability mask, DTC format identifier (0 to 4 defined), 16-bit count (consulted 2026-12-12) | [py-uds knowledge base: services](https://uds.readthedocs.io/en/latest/pages/knowledge_base/service.html); facts only, no text or code copied | Licence not checked |
| `59 01` DTC format identifier values 0x00 saeJ2012_da, 0x01 iso14229_1, 0x03 iso11992_4, section 7.6.2.8.6.1 "SF 0x01 – reportNumberOfDTCByStatusMask" (consulted 2026-12-12; only part of the document was read) | [AUTOSAR Specification of Diagnostics, R22-11 (AP)](https://www.autosar.org/fileadmin/standards/R22-11/AP/AUTOSAR_SWS_Diagnostics.pdf); a standards-body document that maps to the ISO values, not the ISO text itself; facts only, no text copied | Licence not checked |
| Response code 0x78 (response pending): the client keeps waiting, bounded by an overall request timeout | [udsoncan client documentation](https://udsoncan.readthedocs.io/en/v1.17.1/udsoncan/client.html); no code copied | MIT |
| Name of negative response code 0x78 (requestCorrectlyReceived-ResponsePending); P2Server and P2*Server exist as separate time parameters, P2*Server_max is reported in units of 10 ms by DiagnosticSessionControl (consulted 2026-12-13; the explanatory text and default values were NOT seen) | [Wikipedia: Unified Diagnostic Services](https://en.wikipedia.org/wiki/Unified_Diagnostic_Services); [py-uds knowledge base: services](https://uds.readthedocs.io/en/latest/pages/knowledge_base/service.html) (headings and one sentence only); facts only | CC BY-SA 4.0; py-uds licence not checked |
| DiagnosticSessionControl (0x10) request `10 <sessionType>`, sessionType 0x01 = defaultSession (0x02 programming, 0x03 extended, 0x04 safety system, 0x40-0x5F manufacturer, 0x60-0x7E supplier specific); positive response RSID 0x50 with SubFunction (bit 7 suppressPosRspMsgIndicationBit, bits 6-0 session type, both echoing the request) followed by a 16-bit P2Server_max (bits 31-16) and a 16-bit P2*Server_max (bits 15-0); P2Server_max provided directly in milliseconds; P2*Server_max "encoded in units of 10 ms" (consulted 2026-12-13 as the raw reStructuredText source of the page; fetch-tool summary, not a verbatim quote) | [py-uds knowledge base: services](https://uds.readthedocs.io/en/latest/pages/knowledge_base/service.html) ([source text](https://uds.readthedocs.io/en/latest/_sources/pages/knowledge_base/service.rst.txt)); facts only, no text or code copied | Licence not checked |
| `10 01` response layout `50 01 P2 P2*` with P2Server_max at bytes 2-3 and P2*Server_max at bytes 4-5, unit stated as "ms" for both, no byte order stated (consulted 2026-12-13) | [pyudskit: session management](https://pyudskit.readthedocs.io/en/latest/services/session-management/); facts only | Licence not checked |
| Example response `50 01 00 32 13 88` annotated as P2 = 50 ms and P2* = 5000 ms; a simulator page, no byte order stated (consulted 2026-12-13; the example reads as high byte first but that is an inference) | [uds-simulation: sid 0x10](https://uds-simulation.vercel.app/docs/sid_0x10); facts only | Licence not checked |
| P2Server and P2*Server meaning: P2Server is the time after which the server sends its first response; P2*Server is the additional time allowed for the final response after a response pending (0x78); defaults 50 ms and 5000 ms; unit milliseconds, no resolution stated (consulted 2026-12-13) | [py-uds: UDS time parameters](https://uds.readthedocs.io/en/latest/_sources/pages/knowledge_base/time_parameters.rst.txt); [pyudskit: timing parameters](https://pyudskit.readthedocs.io/en/latest/concepts/timing/) (same defaults, "extended response time after RCRRP") | Licence not checked |
| 11-bit OBD-II identifiers (functional 7DF, physical 7E0 to 7E7, responses 7E8 to 7EF, response = request + 8) and padding byte CC (consulted 2026-11-30) | [Wikipedia: OBD-II PIDs](https://en.wikipedia.org/wiki/OBD-II_PIDs) | CC BY-SA 4.0 |
| 29-bit OBD-II identifiers (functional 18DB33F1, physical request 18DAxxF1, response 18DAF1xx) (consulted 2026-12-11) | [ISO 15765-4:2005](https://law.resource.org/pub/us/cfr/ibr/inc/iso/iso.15765-4.2005.pdf), 6.3.2.3, public copy; newer editions exist and were not checked | ISO copyright; identifier values used as facts, no text copied |

## Verification status of UDS `59 01`

Response implemented in `UdsParser.ParseDtcCountByStatusMask`. **No part of it has been verified against ISO 14229-1 or on real hardware.** The ISO text could not be read (the public copy found is not machine-readable; the standard is paid).

### Confirmed by a standards-body document (AUTOSAR R22-11, not ISO)

| Item | What was confirmed | Limit of the check |
| --- | --- | --- |
| DTC format identifier values | 0x00 = saeJ2012_da, 0x01 = iso14229_1, 0x03 = iso11992_4 (AUTOSAR section 7.6.2.8.6.1, requirements SWS_DM_00061 and SWS_DM_00062, as summarised by the fetch tool) | Only part of the document was read (about characters 0 to 100000 and 200000 to 300000 of 1237940). Values 0x02 and 0x04 were not seen in AUTOSAR. The code does not interpret the value; it reports it as received. |
| Availability mask exists in 0x19 positive responses | AUTOSAR mentions the DTCStatusAvailabilityMask in 0x19 responses (SWS_DM_00966) | Its position in `59 01` was not seen in the text read. |

### Not confirmed yet: based only on py-uds (informal, licence not checked)

| Item | As implemented | Status |
| --- | --- | --- |
| Field order | availability mask, then DTC format identifier, then count | py-uds only. Not a verified ISO fact. |
| Size and byte order of the count | 2 bytes, high byte first | py-uds only. Not a verified ISO fact. The AUTOSAR text read did not show it. |
| Bit 7 of the echoed sub-function | Ignored when comparing the report type (suppress-response bit) | py-uds only. Not a verified ISO fact. |
| Format identifier values 0x02 and 0x04 | Accepted and reported as received | py-uds only. |
| Total response length | Exactly 6 bytes, otherwise `InvalidResponse` | Follows from the three items above, so it is also unverified. |

A positive result in simulated tests only shows that the parser matches the simulated ECU written by the same author.

## Verification status of UDS `10 01` (default session)

Implemented in `UdsSessionControl` and `UdsReader.StartDefaultSessionAsync`. **Nothing here was verified against ISO 14229-1, AUTOSAR or real hardware**; every fact comes from informal documentation pages (py-uds, pyudskit, a simulator page) read through a fetch tool that summarises rather than quotes.

| Item | As implemented | Status |
| --- | --- | --- |
| Request | `10 01` (suppress bit never set) | Agreed by py-uds, pyudskit and the simulator page. Not ISO-verified. |
| Response layout | `50 01` then two 16-bit fields, exactly 6 bytes; the echoed session type must be 0x01 | Layout agreed by py-uds and pyudskit. Not ISO-verified. The length check is this project's strictness. |
| Byte order of the two fields | High byte first | **Not stated in words by any page.** py-uds gives bit positions (P2 in bits 31-16, P2* in bits 15-0) and the simulator example `00 32` = 50 reads high byte first; both are inferences. Unverified. |
| P2Server_max unit | Milliseconds (`UdsSessionInfo.P2ServerMax`) | py-uds and pyudskit agree. Not ISO-verified. |
| **P2*Server_max unit** | Raw value is kept in `P2StarServerMaxRaw`; `P2StarServerMaxIfTenMillisecondUnits` multiplies by 10 ms | **Sources conflict.** py-uds says units of 10 ms; pyudskit lists "ms"; the simulator example (`13 88` = 5000 ms) only fits plain milliseconds. Not resolved, so no code relies on this conversion. |
| Defaults before any session response | P2Server 50 ms, P2*Server 5000 ms | py-uds and pyudskit agree on the defaults. They are not used by the code; `IsoTpOptions.PendingResponseTimeout` (5 s) is a separate temporary value. |

**Not wired into the response-pending (0x78) wait.** The unit of P2* is unresolved and the byte order is inferred, so the values from `10 01` are only reported to the caller. They must not extend or shorten any wait until the P2* unit is confirmed from ISO 14229-1 or an ECU. Tests assert only the raw 16-bit fields.

`10 01` can end a session the ECU is in (for example an extended session). It is therefore sent only on an explicit call. Not implemented: other session types, `10 81` (suppress positive response), and any use of the answer to keep or change other behaviour.

## Verification status of OBD-II service 04 (Clear DTC)

Implemented in `Obd2ClearDtcs` and `Diagnostic.Core.DtcClearer`. **Only the existence and the effect on stored codes and the check engine light were found in a source; the wire format was not.**

| Item | As implemented | Status |
| --- | --- | --- |
| Request | The single byte `04`, no PID | Wikipedia says the service takes no PID. No request example was seen. Not verified against SAE J1979 or ISO 15031-5 (not read). |
| Positive response | Exactly `44` | **Derived, not sourced:** it follows from the general rule that a positive response SID is the request SID plus 0x40 (used for services 01, 02, 03, 07, 09 and UDS). No page read gave a service 04 response example. |
| What is cleared | Reported only as "accepted" | Wikipedia: stored trouble codes and the MIL. Other effects (freeze frame, readiness monitors, permanent codes staying) were not confirmed from a source, so the code makes no claim about them. |
| Preconditions (ignition on, engine off) | Not checked | Not found in any source read. The ECU may reject the request with a negative response, which is reported as not successful. |
| Result check | None | `Success` only means the ECU answered `44`. The caller must read the codes again. |

Safety: the service changes the vehicle and erases data that may be needed for diagnosis, so `DtcClearer.ClearAsync` sends nothing unless the caller passes `confirmed: true`. The simulated adapters do not implement service 04 and answer service-not-supported, so no simulated clear result exists. UDS ClearDiagnosticInformation (0x14) is not implemented: its group-of-DTC format was not verified.

## Attribution and licence review

- `Obd2/Obd2PidCatalog.cs` and the bit tables in `Obd2/Obd2MonitorStatus.cs` are adapted from Wikipedia contributors and are offered under CC BY-SA 4.0.
- **Project owner review needed before commercial distribution:** CC BY-SA requires attribution and share-alike for adaptations.

## Left out on purpose

- PIDs 07, 08, 09, 3D, 3E, 3F, 48 to 4C and 4E: the formula cells read as empty in the consulted text, so no formula is assumed.
- Permanent DTCs (service 0A): the consulted text names the service but gives no response format.
- UDS ClearDiagnosticInformation (0x14).

## Assumptions not confirmed by the sources above

Each is marked in code or listed here and must be confirmed with real hardware:

- VIN response may carry a leading item count byte `01`.
- DTC responses with an odd body length start with a count byte.
- UDS `59 02` response layout: availability mask followed by 4-byte records.
- UDS `59 01` response layout (availability mask, DTC format identifier, two-byte count, high byte first) matches the py-uds knowledge base (consulted 2026-12-12). The format identifier is reported as received and not interpreted. Not verified against ISO 14229-1 or real hardware. See "Verification status of UDS `59 01`" for what AUTOSAR did and did not confirm.
- UDS `10 01` response layout, byte order and the P2 and P2* units: see "Verification status of UDS `10 01`". The P2* unit is in conflict between sources.
- OBD-II service 04: request `04` and response exactly `44`; see "Verification status of OBD-II service 04 (Clear DTC)".
- ECU discovery: an ECU answers within the listen window chosen by the caller, and the caller already knows whether the bus uses 11-bit or 29-bit identifiers (no automatic detection).
- ISO-TP consecutive frame sequence starts at 1 and wraps to 0; reserved STmin values are treated as 127 ms.
- Response pending (NRC 0x78), ISO-TP path: a reply `7F <same service> 78` is never returned as a result. The first reply must arrive within the request timeout. After each pending reply the transport waits again for `IsoTpOptions.PendingResponseTimeout` (default 5 s), at most `MaxPendingResponses` (64) pending replies and `MaxPendingWait` (30 s) in total counted from the first one; reaching a limit or silence gives Timeout (`ResponsePendingLimit` or `ResponsePendingTimeout`). **These three numbers are temporary engineering values; none comes from a verified source.** The real P2*server_max is negotiated through DiagnosticSessionControl; only the default session (`10 01`) is implemented and its P2* unit is unresolved, so the answer is not used. No default value was confirmed in the text consulted on 2026-12-13. Real ECUs may need different values. The Core guard (`DiagnosticOptions.ResponsePendingWait`, default 30 s) must not be shorter than the adapter's `MaxPendingWait`. Adapters that are not ISO-TP (for example a VCI that handles 0x78 itself) are not covered.
- Meaning mapping of response codes to `OperationStatus`: 11/12 Unsupported, 7E/7F NotApplicable, all others Failed.
- Freeze frame: only frame 0 is read, and the service 01 support list selects the PIDs to request.
- Monitor status: reserved bits are ignored, and one ECU answers.
- No DTC descriptions are provided by this layer.
- ECU information: services 22 and 09 use the addressing of the current connection, and no diagnostic session is opened.
- ECU information: response code 31 to service 22 means that the ECU does not offer the identifier.
- ECU information: identifier data is shown as text only when it is printable ASCII, because the sources give no encoding.
- Service 09 PIDs 04 and 0A may carry a leading item count byte. An ECU name with 00 bytes inside it is not decoded.
