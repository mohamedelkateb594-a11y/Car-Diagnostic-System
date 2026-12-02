# VehicleData (Developer B)

> **STATUS: ON HOLD – do not merge.** The `Microsoft.Data.Sqlite` dependency (and the temporary NuGet audit
> suppression in `VehicleData.csproj`) are not approved. See `docs/vehicle-data/DEPENDENCY_PROPOSAL_SQLITE.md`.
> Update-package signing is a proposal only: `docs/vehicle-data/PACKAGE_SIGNING_DESIGN.md`.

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

### Enabling the dedicated CI workflow (manual step for the owner)
The complete workflow is in `tools/data-import/ci/vehicle-data-ci.yml`. To activate it, copy it by hand to
`.github/workflows/vehicle-data-ci.yml` (same file name) and commit with an account that may modify workflows.
It runs the Python tests, builds the real database from the reviewed sources, then runs the C# tests against it.

Locally:
```
cd tools/data-import && python3 -m unittest discover -s tests -v
python3 -m vehicle_db init --db /tmp/vehicle-definitions.db
VEHICLE_DEFS_DB=/tmp/vehicle-definitions.db dotnet test tests/VehicleData.Tests/VehicleData.Tests.csproj
```

## Notes
- Temporary decisions are commented in code: no VIN lookup (no VIN data exists), PIDs attach only to generic
  ECUs, generic data is `SupportLevel.Unknown`, confidence values are fixed by query specificity.
- Unit tests use invented rows labelled `sample_unverified` plus the real schema file.
- Database updates need no app rebuild: `python3 -m vehicle_db update --db FILE update_vN.json`
  (SHA-256 integrity + strictly increasing version). SHA-256 is **not** a substitute for a digital signature.
