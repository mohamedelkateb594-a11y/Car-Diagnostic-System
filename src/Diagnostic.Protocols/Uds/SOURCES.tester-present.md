# UDS TesterPresent (3E 00): sources and assumptions

Consulted 2026-12-13. **Nothing here was verified against ISO 14229-1 or real hardware.** Other sources of the protocol layer: `../SOURCES.md`.

| Item | Source | Licence |
| --- | --- | --- |
| TesterPresent: request SID 0x3E, response SID 0x7E; sub-function is one byte: bit 7 suppressPosRspMsgIndicationBit (1 = suppress the positive response), bits 6-0 zeroSubFunction where only 0x00 is defined and 0x01-0x7F are reserved; the positive response echoes the sub-function; the service performs no diagnostic action and any diagnostic request restarts the server's S3 timer (fetch-tool summaries of the py-uds page; the Wikipedia page only names the service and says servers must not leave their current diagnostic session) | [py-uds knowledge base: services](https://uds.readthedocs.io/en/latest/pages/knowledge_base/service.html); [Wikipedia: Unified Diagnostic Services](https://en.wikipedia.org/wiki/Unified_Diagnostic_Services); facts only, no text or code copied | py-uds licence not checked; Wikipedia CC BY-SA 4.0 |

## Left out on purpose

- TesterPresent with the suppress-positive-response bit set (`3E 80`): the transport expects one reply to every request, so this variant is not offered.

## Assumptions not confirmed by the sources above

Each is marked in code or listed here and must be confirmed with real hardware:

- TesterPresent: the answer to `3E 00` must be exactly `7E 00`; anything else is `InvalidResponse`. Not verified against ISO 14229-1 or real hardware.
- TesterPresent keep-alive: the ECU's session timeout (S3server) was not verified, so the ping interval is chosen by the caller and there is no built-in default. Whether a ping is needed at all depends on a diagnostic session being active; only the default session (`10 01`, PR #35) can be started, so the keep-alive only proves that the ECU still answers.
