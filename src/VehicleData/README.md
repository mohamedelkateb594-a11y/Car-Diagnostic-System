# VehicleData (Developer B)

> **STATUS:** Stage 1 (JSON backend next to the SQLite one) is merged and CI is green (PR #14). The SQLite package was
> upgraded to 10.0.12 and the CVE audit suppression removed (owner decision B). Updating definition data without a
> rebuild is implemented (`DefinitionDataUpdater`). Open: whether to remove the SQLite code (stage 2).

Read-only C# access to vehicle definitions.

## JSON backend (the target)
- Data file = the **same payload format** that `tools/data-import` validates
  (`data/vehicle-definitions/sources/seed_data.json`) with an optional `meta` block:
  `{"meta": {"format_version": 1, "data_version": 12, "generated_at": "2026-12-02T00:00:00Z"}, ...}`.
  Without `meta` the file counts as unversioned (`DataVersion` 0). Optional per-ECU `dids` and `supported_services`
  lists are read by C# only (the Python importer ignores them).
- `VehicleDefinitionLoader` (System.Text.Json, no new package) validates the whole file before exposing anything and
  throws `VehicleDefinitionFormatException` (codes `DEFS_NOT_FOUND`, `DEFS_TOO_LARGE`, `DEFS_NOT_JSON`,
  `DEFS_FORMAT_UNSUPPORTED`, `DEFS_INVALID`). Rules mirror the import tool: provenance and licence required,
  `cross_checked`/`verified`/`official` need url, date and notes, DTC code shape, formula character whitelist,
  duplicates rejected, unknown verification values rejected, 16 MB limit.
- `JsonVehicleDefinitionRepository : IVehicleDefinitionReader` – same operations, signatures and ID formats
  (`v:<n>`, `e:<n>`, `PID:0x..`, `DID:0x....`) as `SqliteVehicleDefinitionRepository`.
- `JsonDefinitionInfoReader` – same `DefinitionDatabaseInfo` result (format version, data version, row counts with the
  former table names, sample-data flag). `DefinitionDataLocator` – `VEHICLE_DEFS_JSON` or `vehicle-definitions.json`
  next to the app.
- `VehicleDefinitionSet.ContentSha256` – SHA-256 of the exact file bytes: an integrity check **only, not a signature**
  (see `docs/vehicle-data/PACKAGE_SIGNING_DESIGN.md`).

## Updating data without rebuilding the app
`DefinitionDataUpdater.Install(candidatePath, targetPath)`:
1. reads the candidate once and validates it with `VehicleDefinitionLoader` (nothing is written if it is invalid);
2. refuses an update that is not newer (`meta.data_version`) than the installed file (`UPDATE_NOT_NEWER`), unless
   `allowDowngrade: true`; an identical file returns `AlreadyCurrent`;
3. refuses a file with `sample_unverified` sources over reviewed data (`UPDATE_SAMPLE_DATA`), unless
   `allowSampleData: true`;
4. writes the validated bytes to a temp file beside the target, re-validates it, then swaps it in; the previous file
   stays as `<target>.bak`. Any failure leaves the current file untouched;
5. `DefinitionDataUpdater.Rollback(targetPath)` validates and restores the `.bak` file.

**Limit:** this does not prove who made the file (no signature check yet). Call the Ed25519 verification from
`PACKAGE_SIGNING_DESIGN.md` before `Install` once it is implemented. The app must reload the file after an install.

### Behaviour differences from the SQLite version (intentional)
1. `FindDtcAsync` does not return entries flagged `is_generic: false` (manufacturer-specific, unchecked wording).
2. Invalid files are rejected as a whole at load time (SQLite failed per query).
3. IDs are positions in the file (generic ECUs first); they are only stable within one file version.
4. Unknown `verification` values are rejected instead of being demoted to `SampleUnverified`.

## Contracts
Only official types from `src/Contracts` are used for anything shared: `OperationResult<T>`/`OperationStatus`,
`DtcRecord` (`FindDtcAsync`), `VehicleIdentity` (`VehicleIdentityMapper`), `SupportLevel`. No contract file changed.
`IVehicleDefinitionReader` and `Models.cs` types are local to VehicleData.

## Migration status
| Stage | Content | State |
|---|---|---|
| 1 | JSON loader/repository/info reader/locator + tests (fixture and the real seed file) | **Done**, merged (PR #14), CI green |
| 1b | `Microsoft.Data.Sqlite` 10.0.12, audit suppression removed | **Done** (owner decision B) |
| 1c | `DefinitionDataUpdater` (validated atomic install, backup, rollback) + tests | pushed on `dev-b/definition-updater`, awaiting CI |
| 2 | Remove `SqliteVehicleDefinitionRepository.cs`, SQLite info reader, `DefinitionDatabaseLocator.cs`, SQLite tests and the `Microsoft.Data.Sqlite` package; keep the `DefinitionDatabaseInfo` record | **Open – needs owner confirmation** (decision B kept SQLite; decision D targets JSON only) |
| 3 | Python `vehicle_db` DB commands become optional authoring tools; decide whether to add an `export-json` command | open decision |

## Verification
The projects are in `CarDiagnosticSystem.sln`, so `ci.yml` builds and tests them (`-warnaserror`). The JSON and
updater tests need neither Python nor a database. The optional dedicated workflow is
`tools/data-import/ci/vehicle-data-ci.yml`.

Locally: `dotnet test tests/VehicleData.Tests/VehicleData.Tests.csproj`

## Notes
- Temporary decisions are commented in code: no VIN lookup (no VIN data exists), PIDs attach only to generic
  ECUs, generic data is `SupportLevel.Unknown`, confidence values are fixed by query specificity.
- Fixture tests use invented rows labelled `sample_unverified`.
- Signed update packages (authenticity) are designed but not implemented: `docs/vehicle-data/PACKAGE_SIGNING_DESIGN.md`.
