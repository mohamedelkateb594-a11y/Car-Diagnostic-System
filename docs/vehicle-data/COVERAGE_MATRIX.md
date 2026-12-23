# Vehicle data coverage and limitations (COV-305)

Source of truth: `data/vehicle-definitions/sources/seed_data.json`. This is a small sample set, not market coverage.
The tables describe **definitions only**. This document records no test on a vehicle or VCI.

## Vehicles

| Make | Model (generation) | Years | Engine code | Engine | Fuel | Market | Source key |
|---|---|---|---|---|---|---|---|
| Toyota | Corolla (E210) | 2019 onwards | M20A-FKS | 2.0 Dynamic Force | petrol | not recorded | `toyota-corolla-e210` |
| Toyota | Corolla (E210) | 2019 onwards | 2ZR-FXE | 1.8 Hybrid | hybrid | not recorded | `toyota-corolla-e210` |
| Honda | Civic (FC) | 2016-2021 | L15B7 | 1.5 VTEC Turbo | petrol | not recorded | `honda-civic-fc` |
| Honda | Civic (FC) | 2016-2021 | R18Z1 | 1.8 i-VTEC | petrol | not recorded | `honda-civic-fc` |
| Volkswagen | Golf (Mk7) | 2014-2020 | CZCA | 1.4 TSI | petrol | not recorded | `vw-golf-mk7` |
| Volkswagen | Golf (Mk7) | 2013-2018 | CRBC | 2.0 TDI | diesel | not recorded | `vw-golf-mk7` |
| Hyundai | Elantra (AD) | 2016-2020 | G4FG | 1.6 MPI | petrol | not recorded | `hyundai-elantra-ad` |
| Hyundai | Accent (RB) | 2011-2017 | G4FA | 1.4 MPI | petrol | not recorded | `hyundai-accent-rb` |
| Hyundai | Accent (RB) | 2011-2017 | G4LC | 1.4 Kappa MPI | petrol | not recorded | `hyundai-accent-rb` |
| Hyundai | Accent (RB) | 2011-2015 | G4FC | 1.6 MPI | petrol | AU | `hyundai-accent-rb-au` |
| Ford | Focus (Mk3) | 2012-2018 | M1DA | 1.0 EcoBoost | petrol | not recorded | `ford-focus-mk3` |
| Nissan | Sunny (N17) | 2011 onwards | HR15DE | 1.5 MPI | petrol | not recorded | `nissan-sunny-n17` |

## Diagnostic definitions (not specific to the vehicles above)

| Kind | Count | Content |
|---|---|---|
| Generic ECU addresses | 3 | Engine 7E0/7E8, transmission 7E1/7E9, functional 7DF (ISO 15765-4, 11 bit, 500k) |
| Generic DTCs | 24 | P0100, P0101, P0105, P0110, P0115, P0120, P0130, P0171, P0172, P0300, P0301, P0302, P0303, P0304, P0335, P0340, P0420, P0442, P0455, P0500, P0505, P0562, U0100, U0121 |
| Manufacturer-dependent DTCs | 2 | B0001, C0035 (not to be shown as generic meanings) |
| Mode 01 PIDs | 15 | 0x04-0x07, 0x0B-0x0D, 0x0F-0x11, 0x1F, 0x2F, 0x42, 0x46, 0x5C |
| UDS DIDs | 9 | F186, F187, F189, F18A, F18C, F190, F191, F193, F195 |
| Service identifiers | 20 | 9 OBD, 11 UDS |

## Limitations

- A listed service identifier does not mean the application implements it or that a vehicle supports it.
- No manufacturer-specific ECU maps, PIDs, DIDs, coding, adaptation or active-test definitions are included.
- DTC descriptions were not checked against the SAE J2012 text. PIDs still need checking against SAE J1979.
- Hyundai engine codes are market dependent. The Accent 1.6 row is documented for Australia only; other Accent
  engines sold in other markets are not listed. "not recorded" does not mean all markets.
- VIN lookup: `data/vin/vin_sources.json` had no WMI rows when this was written, so no manufacturer is named from a VIN.
- Several sources carry their own terms (Wikipedia CC BY-SA 4.0, third-party sites). The project owner must review
  them before commercial distribution.

## Updating

Change this file in the same pull request as the seed data. `CoverageDocumentTests` compares the vehicle rows and the
diagnostic counts and codes with the seed.
