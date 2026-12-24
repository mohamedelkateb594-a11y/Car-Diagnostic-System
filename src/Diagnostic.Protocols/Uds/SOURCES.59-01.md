# UDS `59 01`: re-read of the layout (2026-12-13)

This file **corrects and narrows** what `../SOURCES.md` says about `59 01`; where the two differ, this file is the newer reading. **Nothing here is verified against ISO 14229-1 or real hardware.** A further search on 2026-12-13 found no freely readable copy of ISO 14229-1.

| Item | Source | Licence |
| --- | --- | --- |
| Re-read of the response table (fetch-tool summary): five fields in this order: RSID 0x59; SubFunction (bit 7 suppressPosRspMsgIndicationBit, bits 6-0 reportType 0x01); DTCStatusAvailabilityMask, 8 bits; DTCFormatIdentifier, 8 bits; DTCCount, 16 bits. **The page does not state the byte order of DTCCount.** | [py-uds knowledge base: services](https://uds.readthedocs.io/en/latest/pages/knowledge_base/service.html); facts only, no text or code copied | Licence not checked |

Re-checked 2026-12-23: the layout (6 bytes in total) is unchanged. One further secondary example, `59 01 79 01 00 03` in [udssimulator.com](https://udssimulator.com/docs/sid_0x19) (facts only), fits it; the page gives no field table. Still not verified against ISO 14229-1.

## Status of each item (replaces the table "Not confirmed yet" in `../SOURCES.md`)

| Item | As implemented | Status |
| --- | --- | --- |
| Field order | availability mask, then DTC format identifier, then count | py-uds only (two reads, same source). Not a verified ISO fact. |
| Size of the count | 2 bytes | py-uds only (16 bits). Not a verified ISO fact. |
| Byte order of the count | High byte first | **Not stated by py-uds either.** Assumed from the usual big-endian layout of multi-byte UDS fields. Unverified. Tests do not pin it. (`../SOURCES.md` says py-uds gave it; that was wrong.) |
| Bit 7 of the echoed sub-function | Ignored when comparing the report type (suppress-response bit) | py-uds describes bit 7 of the sub-function as suppressPosRspMsgIndicationBit; whether a server echoes it in `59 01` is not confirmed. |
| Format identifier values 0x02 and 0x04 | Accepted and reported as received | py-uds only. |
| Total response length | Exactly 6 bytes, otherwise `InvalidResponse` | Follows from the items above, so it is also unverified. |

Tests that go through the engine (`UdsDtcCountEngineTests`) assert only behaviour that does not depend on the unverified items above.
