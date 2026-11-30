# VehicleData (Developer B)

Read-only C# access to the SQLite vehicle-definition database built by `tools/data-import`.

**Status: written but NOT built or tested.** The authoring environment had no .NET SDK and no network, so
`dotnet build` / `dotnet test` have never been run on this code. Run before reviewing:

```
dotnet test tests/VehicleData.Tests/VehicleData.Tests.csproj
```

The projects are deliberately **not** in `CarDiagnosticSystem.sln` (owned by Developer A) so CI cannot break
because of unbuilt code. Add them after the first green local run.

- Types in `Models.cs` / `IVehicleDefinitionRepository.cs` are provisional and mirror API_CONTRACTS.md 6.1
  (proposal branch `contract/vehicle-definition-metadata`, unapproved). They move to `src/Contracts` once approved.
- New dependency: `Microsoft.Data.Sqlite` (MIT). Needs project-owner OK per DEVELOPMENT_RULES.md section 3.
- Temporary decisions are commented in code: no VIN lookup (no VIN data exists), PIDs attach only to generic
  ECUs, generic data is `SupportLevel.Unknown`, confidence values are fixed by query specificity.
- Tests use invented rows labelled `sample_unverified`, plus the real schema file.
- Build the database first for real use: `cd tools/data-import && python3 -m vehicle_db init --db vehicle-definitions.db`.
