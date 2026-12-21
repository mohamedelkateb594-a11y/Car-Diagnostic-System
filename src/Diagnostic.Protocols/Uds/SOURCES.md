# UDS DiagnosticSessionControl 10 01 (default session): sources

Consulted 2026-12-13. **Nothing here was verified against ISO 14229-1, AUTOSAR or real hardware**; every fact comes from informal documentation pages (py-uds, pyudskit, a simulator page) read through a fetch tool that summarises rather than quotes. Other sources of the protocol layer: `../SOURCES.md`.

| Item | Source | Licence |
| --- | --- | --- |
| DiagnosticSessionControl (0x10) request `10 <sessionType>`, sessionType 0x01 = defaultSession (0x02 programming, 0x03 extended, 0x04 safety system, 0x40-0x5F manufacturer, 0x60-0x7E supplier specific); positive response RSID 0x50 with SubFunction (bit 7 suppressPosRspMsgIndicationBit, bits 6-0 session type, both echoing the request) followed by a 16-bit P2Server_max (bits 31-16) and a 16-bit P2*Server_max (bits 15-0); P2Server_max provided directly in milliseconds; P2*Server_max "encoded in units of 10 ms" (raw reStructuredText source of the page; fetch-tool summary, not a verbatim quote) | [py-uds knowledge base: services](https://uds.readthedocs.io/en/latest/pages/knowledge_base/service.html) ([source text](https://uds.readthedocs.io/en/latest/_sources/pages/knowledge_base/service.rst.txt)); facts only, no text or code copied | Licence not checked |
| `10 01` response layout `50 01 P2 P2*` with P2Server_max at bytes 2-3 and P2*Server_max at bytes 4-5, unit stated as "ms" for both, no byte order stated | [pyudskit: session management](https://pyudskit.readthedocs.io/en/latest/services/session-management/); facts only | Licence not checked |
| Example response `50 01 00 32 13 88` annotated as P2 = 50 ms and P2* = 5000 ms; a simulator page, no byte order stated (the example reads as high byte first but that is an inference) | [uds-simulation: sid 0x10](https://uds-simulation.vercel.app/docs/sid_0x10); facts only | Licence not checked |
| P2Server and P2*Server meaning: P2Server is the time after which the server sends its first response; P2*Server is the additional time allowed for the final response after a response pending (0x78); defaults 50 ms and 5000 ms; unit milliseconds, no resolution stated | [py-uds: UDS time parameters](https://uds.readthedocs.io/en/latest/_sources/pages/knowledge_base/time_parameters.rst.txt); [pyudskit: timing parameters](https://pyudskit.readthedocs.io/en/latest/concepts/timing/) (same defaults, "extended response time after RCRRP") | Licence not checked |

## Verification status

Implemented in `UdsSessionControl` and `UdsReader.StartDefaultSessionAsync`.

| Item | As implemented | Status |
| --- | --- | --- |
| Request | `10 01` (suppress bit never set) | Agreed by py-uds, pyudskit and the simulator page. Not ISO-verified. |
| Response layout | `50 01` then two 16-bit fields, exactly 6 bytes; the echoed session type must be 0x01 | Layout agreed by py-uds and pyudskit. Not ISO-verified. The length check is this project's strictness. |
| Byte order of the two fields | High byte first | **Not stated in words by any page.** py-uds gives bit positions (P2 in bits 31-16, P2* in bits 15-0) and the simulator example `00 32` = 50 reads high byte first; both are inferences. Unverified. |
| P2Server_max unit | Milliseconds (`UdsSessionInfo.P2ServerMax`) | py-uds and pyudskit agree. Not ISO-verified. |
| **P2*Server_max unit** | Raw value is kept in `P2StarServerMaxRaw`; `P2StarServerMaxIfTenMillisecondUnits` multiplies by 10 ms | **Sources conflict.** py-uds says units of 10 ms; pyudskit lists "ms"; the simulator example (`13 88` = 5000 ms) only fits plain milliseconds. Not resolved, so no code relies on this conversion. |
| Defaults before any session response | P2Server 50 ms, P2*Server 5000 ms | py-uds and pyudskit agree on the defaults. They are not used by the code; `IsoTpOptions.PendingResponseTimeout` (5 s) is a separate temporary value. |

**Not wired into the response-pending (0x78) wait.** The unit of P2* is unresolved and the byte order is inferred, so the values from `10 01` are only reported to the caller. They must not extend or shorten any wait until the P2* unit is confirmed from ISO 14229-1 or an ECU. Tests assert only the raw 16-bit fields. (The 0x78 wait values in `../SOURCES.md` stay temporary engineering values.)

`10 01` can end a session the ECU is in (for example an extended session). It is therefore sent only on an explicit call. Not implemented: other session types, `10 81` (suppress positive response), and any use of the answer to keep or change other behaviour.
