# Vehicle definitions (Developer B)

Versioned, licensed vehicle / ECU / DTC / PID / DID metadata. Tasks: FND-005, B-101..B-105 (`TASKS.md`).

| folder | content |
|---|---|
| `schemas/vehicle-definitions.sql` | SQLite schema (v2). Every data row points to `data_sources` (name, URL, licence, retrieval date, verification level). |
| `sources/*.json` | Reviewed datasets in the import payload format (loaded by `tools/data-import init`). |
| `samples/*.json` | **Demo data only** (invented, `sample_unverified`). Never mixed into `sources/`; a test enforces both directions. |
| `reports/` | Verification reports (DTC pass of 2026-11-28). |

The runtime database is **built** from these files (`python -m vehicle_db init --db vehicle-definitions.db`, see `tools/data-import/README.md`); the `.db` file is not committed.

## Verification levels
| level | meaning |
|---|---|
| `standard` | public standard identifier, not independently cross-checked (also UNCHECKED OEM-specific DTCs, see their notes) |
| `cross_checked` | confirmed in 2+ public sources (URLs in `notes`); not the SAE/ISO text |
| `official` | one official government dataset (NHTSA vPIC), not cross-checked |
| `verified` | confirmed against the standard text or OEM documentation (none yet) |
| `sample_unverified` | illustrative only (`samples/`) |

Missing data is stored as NULL with an explicit status (`engine_status = 'unavailable_from_source'`), never as a placeholder or zero. Confirmed queries (`confirmed_only`) return only `cross_checked`/`verified` data with a known engine.

## Datasets, sources and licences (retrieved 2026-11-27/28)
| dataset | file | source | licence / terms | level |
|---|---|---|---|---|
| Vehicles: 6 models, 9 engines | `seed_data.json` | Wikipedia (Corolla E210, Civic 10th gen, HR engine), NHTSA TSBs, parts/fitment catalogs; URLs and discrepancies per source in `notes` | facts only, no text copied; Wikipedia text is CC BY-SA 4.0 (attribution kept in `notes`) | cross_checked |
| PIDs 0x04-0x5C (15) | `seed_data.json` | SAE J1979 as documented by Wikipedia OBD-II PIDs, csselectronics, x-engineer, slideshare deck | facts only; names written by the project | cross_checked |
| PID bitmaps 0x00/0x20/0x40 | `pid_support.json` | same | same | cross_checked |
| DTCs: 24 of 26 | `seed_data.json` | batch (edmunds, iatn, generic list) + one source per code (OEM bulletins on NHTSA) | code numbers are identifiers; short labels quoted, descriptions are project paraphrases | cross_checked |
| DTCs B0001, C0035 | `seed_data.json` | evidence summarised in `notes` | OEM-specific, `is_generic = 0` | UNCHECKED (`standard`) |
| UDS services/DIDs, CAN IDs, OBD services | `seed_data.json` | ISO 14229 / 15765-4 / SAE J1979 identifiers | facts only; names written by the project | standard |
| More vehicles (model names per make/year) | produced by `vpic-fetch`, not committed | NHTSA vPIC API | NHTSA Terms of Use (public information, rate controlled) | official, engine unavailable |

## Known limits
- Licence review: Wikipedia-derived facts are CC BY-SA 4.0 (share-alike); a project-owner review is needed before commercial distribution (`DEVELOPMENT_RULES.md` section 6).
- Nothing is `verified`: the SAE/ISO texts and OEM documentation were not available.
- Elantra AD 1.6 engine code is market-dependent (G4FG vs G4FC); Toyota 2ZR-FXE displacement 1797 vs 1798 cc across sources.
- vPIC coverage is US-oriented (49 CFR 565 submittals), not global; its external IDs are not stored.
- The C# `IVehicleDefinitionRepository` (API_CONTRACTS.md section 6) is not implemented: its metadata types are only "suggested" and not in `src/Contracts`. See the open questions in the issue linked from the PR.
