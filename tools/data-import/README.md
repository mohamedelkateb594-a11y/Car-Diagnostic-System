# data-import (Developer B)

Validates and imports vehicle-definition data into SQLite (`data/vehicle-definitions`). Python 3.10+, standard library only, no packages to install.
This tool is not part of the .NET build. Its tests run in the VehicleData CI workflow, and by hand:

```
cd tools/data-import
python3 -m unittest discover -s tests -v
```

## Commands (`python -m vehicle_db ...`, run inside `tools/data-import`)
```
init     --db vehicle-definitions.db [--no-seed]   # schema + reviewed datasets from data/vehicle-definitions/sources
validate payload.json                              # check a payload, touch nothing
import   --db FILE payload.json [--on-conflict fail|skip|update]
pack     payload.json --version N -o update_vN.json
update   --db FILE update_vN.json [--on-conflict ...]   # checksum + strictly increasing version
info     --db FILE                                 # counts, data version, sources by verification level
search   --db FILE [--make --model --engine --year] [--confirmed-only] [--dtcs]
coverage [--db FILE] [--format md|json] [-o FILE]  # what the data covers and what it does not
vpic-fetch   --make honda toyota --years 2015-2020 --out vpic_payload.json [--save-raw raw/]   # needs internet
vpic-convert raw/*.json --out vpic_payload.json    # offline
```
Exit code 0 = ok, 2 = rejected (message on stderr, database unchanged). `VEHICLE_DEFS_DIR` overrides the data folder.

## Coverage report
`coverage` computes, from the database content only, what the reviewed data covers (manufacturers, models, variants, trouble codes by system, PIDs, identifiers, services, ECUs, sources) and a list of **gaps** derived from those numbers (for example: no vehicle-specific ECU definitions, no confirmed generic codes for a DTC system, sources marked UNCHECKED, variants without a market). It prints Markdown (default) or JSON statistics, or writes a file with `-o`. Without `--db` it reports on the bundled reviewed sources.

The published copy is `docs/vehicle-data/COVERAGE.md`. A test fails when it is out of date; regenerate it after changing the data:
```
python3 -m vehicle_db coverage -o ../../docs/vehicle-data/COVERAGE.md
```
Coverage is not compatibility: a vehicle in the report has engine data from its source, which says nothing about whether it was tested with a VCI.

## Rules the tool enforces
- **Never overwrites silently.** An incoming record that differs from an existing one is a conflict: `import`/`update` refuse by default (`--on-conflict fail`, nothing written); `skip` keeps the existing record; `update` overwrites and reports `updated` in the result. Importing never replaces the source of an existing manufacturer/model or erases a known country.
- **All-or-nothing**, idempotent: re-importing identical data changes nothing.
- **Provenance required**: every record needs a source with licence and verification level; `cross_checked`/`verified`/`official` sources also need URL, retrieval date and notes.
- **Missing engine data** = `engine_code` NULL + `engine_status = 'unavailable_from_source'`; an empty string is rejected.
- **No code execution** from data: PID formulas are parsed with a restricted arithmetic evaluator (`A..D`, `+ - * /`).
- Schema upgrade v1 -> v2 happens in place in `init_db`.

## NHTSA vPIC import
Endpoint `GetModelsForMakeYear` (model names per make and year). No engine data, so those vehicles have `engine_status = 'unavailable_from_source'`, level `official`, market `US` (vPIC is built from US VIN-regulation submittals; coverage is not global). Without `--vehicle-type` the lists include motorcycles/ATVs. The fetcher waits `--delay` seconds between calls and retries 429/5xx; the live service was not reachable from the development sandbox, so fetching is tested with a mocked network plus one saved real response.

## Library use
```python
from vehicle_db import *
c = connect("vehicle-definitions.db"); init_db(c); load_seed(c)
search_vehicles(c, make="toyota", year=2020, confirmed_only=True); lookup_dtc(c, "P0300"); list_dtcs(c, confirmed_only=True)
decode_pid(pid_row, data); decode_supported_pids(0x00, bytes.fromhex("BE1FA813")); pid_support_location(0x0C)
import_payload(c, payload, on_conflict="fail")
```
`services[].risk_level` (read / write / actuate) lets the safety layer gate state-changing operations (`API_CONTRACTS.md` section 8).

## Limits
- Update packages carry sha256 integrity only, not authenticity; add a signature before remote distribution (`updater._verify_integrity`).
