# Dependency decision: SQLite → JSON (APPROVED BY OWNER, 2026-12-02)

Decision: alternative **D** – drop SQLite from the application and read definitions from JSON files. No native
libraries and no new packages (System.Text.Json is part of .NET). This replaces the earlier proposal for
`Microsoft.Data.Sqlite`, which is **not approved** and is to be removed (stage 2 in `src/VehicleData/README.md`).

## Why
- `Microsoft.Data.Sqlite` pulls `SQLitePCLRaw.lib.e_sqlite3` (native SQLite 3.49.1), flagged by NuGet audit as
  GHSA-2m69-gcr7-jv3q / CVE-2025-6965.
- The dataset is small and read-only; SQL search is not needed. Developer A's DTC source already uses JSON.

## Security status (nothing is hidden)
- The audit warning is currently **still suppressed** in `src/VehicleData/VehicleData.csproj` and
  `tests/VehicleData.Tests/VehicleData.Tests.csproj` only because the package is still referenced during the migration.
- Stage 2 removes the package and **both** suppressions in the same commit. No new suppression may be added.
- Remaining warning after stage 2: none expected from this project. Confirm with `dotnet list package --vulnerable
  --include-transitive` and a `-warnaserror` build.

## Impact
- Public operations, ID formats and contract types are unchanged (`JsonVehicleDefinitionRepository` implements
  `IVehicleDefinitionReader` with the same method signatures). Four intentional behaviour differences are listed in
  `src/VehicleData/README.md`.
- Data updates become a file replacement, to be protected later by signed packages
  (`docs/vehicle-data/PACKAGE_SIGNING_DESIGN.md`).
- Python tooling is unaffected (standard library only).
