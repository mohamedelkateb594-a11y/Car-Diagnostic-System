# VehicleData (Developer B)

Read-only C# access to the SQLite vehicle-definition database built by `tools/data-import`.

## Contracts
Only official types from `src/Contracts` are used for anything shared: `OperationResult<T>`/`OperationStatus`
(database info), `DtcRecord` (`FindDtcAsync`), `VehicleIdentity` (`VehicleIdentityMapper`), `SupportLevel`.
`IVehicleDefinitionRepository` and its metadata types are **not** in `src/Contracts`, so this project does not
implement or reference them. `Models.cs` holds VehicleData's own data-layer records (not contracts; nobody else
depends on them). The doc proposal in branch `contract/vehicle-definition-metadata` is independent of this code.

## Verification
The projects are in `CarDiagnosticSystem.sln`, so the existing `ci.yml` builds and tests them (`-warnaserror`).
Real-database integration tests are skipped unless `VEHICLE_DEFS_DB` points to a built database.
A dedicated workflow that also runs the Python tests and the real-DB tests is provided as a template at
`tools/data-import/ci/vehicle-data-ci.yml` (copy it to `.github/workflows/`; pushing workflow files needs the
`workflow` permission, which the automated push did not have).

Locally:
```
cd tools/data-import && python3 -m unittest discover -s tests -v
python3 -m vehicle_db init --db /tmp/vehicle-definitions.db
VEHICLE_DEFS_DB=/tmp/vehicle-definitions.db dotnet test tests/VehicleData.Tests/VehicleData.Tests.csproj
```

## Notes
- Dependency: `Microsoft.Data.Sqlite` (MIT). Needs project-owner OK per DEVELOPMENT_RULES.md section 3.
- Temporary decisions are commented in code: no VIN lookup (no VIN data exists), PIDs attach only to generic
  ECUs, generic data is `SupportLevel.Unknown`, confidence values are fixed by query specificity.
- Unit tests use invented rows labelled `sample_unverified` plus the real schema file.
- Database updates need no app rebuild: `python3 -m vehicle_db update --db FILE update_vN.json`
  (checksum + strictly increasing version); the app only reads the `.db` file.
