# VehicleData (Developer B)

Read-only C# access to the SQLite vehicle-definition database built by `tools/data-import`.

## Contracts
Only official types from `src/Contracts` are used for anything shared: `OperationResult<T>`/`OperationStatus`
(database info), `DtcRecord` (`FindDtcAsync`), `VehicleIdentity` (`VehicleIdentityMapper`), `SupportLevel`.
`IVehicleDefinitionRepository` and its metadata types are **not** in `src/Contracts`, so this project does not
implement or reference them. `Models.cs` holds VehicleData's own data-layer records (not contracts; nobody else
depends on them). The doc proposal in branch `contract/vehicle-definition-metadata` is independent of this code.

## Verification
CI (`.github/workflows/vehicle-data-ci.yml`, a separate workflow, if present on the branch) runs the Python tests and
builds/tests this project with `-warnaserror`, including an integration test against the database built from
`data/vehicle-definitions/sources`.
Locally: `dotnet test tests/VehicleData.Tests/VehicleData.Tests.csproj` (real-database tests are skipped unless
`VEHICLE_DEFS_DB` points to a built database).

## Solution integration (needs Developer A: owns the .sln)
The projects are not yet in `CarDiagnosticSystem.sln`. To add them:
```
dotnet sln CarDiagnosticSystem.sln add src/VehicleData/VehicleData.csproj tests/VehicleData.Tests/VehicleData.Tests.csproj
```

## Notes
- New dependency: `Microsoft.Data.Sqlite` (MIT). Needs project-owner OK per DEVELOPMENT_RULES.md section 3.
- Temporary decisions are commented in code: no VIN lookup (no VIN data exists), PIDs attach only to generic
  ECUs, generic data is `SupportLevel.Unknown`, confidence values are fixed by query specificity.
- Unit tests use invented rows labelled `sample_unverified` plus the real schema file.
- Real use: `cd tools/data-import && python3 -m vehicle_db init --db vehicle-definitions.db`.
