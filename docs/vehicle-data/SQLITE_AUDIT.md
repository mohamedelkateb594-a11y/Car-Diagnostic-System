# SQLite audit (no code, data or schema removed or changed)

## Recommendation
Do not delete SQLite as one block. The application reads JSON, but the Python import tooling still depends on SQLite.

## Uses and dependencies
| Area | Items |
|---|---|
| C# code | `SqliteVehicleDefinitionRepository`, `DefinitionDatabaseInfoReader` |
| Package | `Microsoft.Data.Sqlite` 10.0.12 in `VehicleData.csproj` |
| C# tests | `RepositoryTests`, `RealDatabaseTests`, `OfficialContractTests`, `DatabaseInfoTests`, `SqliteJsonParityTests` |
| Python | `tools/data-import` (init, import, update, info, search, vPIC import) and its tests |
| Schema | `data/vehicle-definitions/schemas/vehicle-definitions.sql` |
| CI | `vehicle-data-ci.yml` runs the Python tests, builds a `.db` and passes it to the C# tests |
| Documents | `README.md`, `ARCHITECTURE.md`, `PROJECT_CONTEXT.md`, `TASKS.md`, module READMEs, `docs/vehicle-data/` |

GitHub code search showed no use of the two C# classes outside `VehicleData` and its tests.

## Coverage compared with JSON
`SqliteJsonParityTests` checks these against the database that CI builds.

| Area | SQLite | JSON used by the app |
|---|---|---|
| Vehicle variants | same | same |
| Input files | every `sources/*.json` | `seed_data.json` only |
| Mode 01 PIDs | 18 | 15: PIDs 0x00, 0x20, 0x40 from `pid_support.json` are missing |
| B0001, C0035 | returned as definitions | not returned (manufacturer-dependent) |

Only the SQLite tooling provides: merging several input files with conflict handling, checksum update packages and vPIC
import. The C# app has its own signed JSON update installer. A tool that builds those signed packages was not looked for.

## Deletion risks
- Removing Python SQLite removes the only importer and vPIC converter found in this audit.
- `OfficialContractTests` and `RepositoryTests` use the SQLite reader; any contract check found only there must first be
  ported to the JSON reader.
- CI fails if the Python steps stay in the workflow after the tool is removed.
- `.db` files already built by users would no longer be readable by the app's library.

## Plan and rollback (each step needs owner approval)
1. Add the three bitmap PIDs to the JSON data path.
2. Port the remaining tests, then remove the C# reader, info reader and package in one PR. Rollback: revert that PR.
3. Replace the importer with a JSON-only one, then remove Python SQLite, schema and CI steps in a second PR.
   Rollback: revert that PR. Tag the last commit that contains SQLite before step 2.
