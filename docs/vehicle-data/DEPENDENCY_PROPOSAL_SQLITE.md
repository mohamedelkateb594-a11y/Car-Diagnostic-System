# Dependency proposal: Microsoft.Data.Sqlite (PENDING OWNER APPROVAL)

Status: **NOT APPROVED. Do not merge the branch that references it, and do not add other dependencies,
until the project owner approves in writing (DEVELOPMENT_RULES.md section 3).**
Author: Developer B. Date: 2026-12-02.

## 1. What is requested
`src/VehicleData/VehicleData.csproj` references `Microsoft.Data.Sqlite` 10.0.0 (MIT) to read the SQLite
vehicle-definition database read-only. It brings `SQLitePCLRaw` (native `e_sqlite3` library) transitively.

## 2. Why it was chosen
- The data layer, the import tool and the update mechanism are already SQLite-based (schema, constraints,
  provenance columns, indexed search). Reading the same file from C# needs an ADO.NET provider.
- Maintained by Microsoft (dotnet/efcore), same release train as the .NET 10 target, MIT licence.
- Parameterised queries, read-only mode, no ORM and no code generation.

## 3. Known issue that needs a decision (security)
The transitive `SQLitePCLRaw.lib.e_sqlite3` 2.1.11 bundles SQLite 3.49.1, flagged by NuGet audit as
GHSA-2m69-gcr7-jv3q / CVE-2025-6965. The branch currently **suppresses** the warning (`NuGetAuditSuppress`) with a
documented rationale (read-only DB, fixed parameterised SQL, DB produced by our own tool). Suppressing an audit
finding is itself a decision for the owner; it is temporary and must be removed once a fixed native library is used.

## 4. Alternatives
| Option | New dependency | Licence | Effect on the project |
|---|---|---|---|
| A. Microsoft.Data.Sqlite (current) | 1 package + native lib | MIT | Smallest code; carries the audit finding above until the native lib is updated |
| B. A + replace native lib (e.g. SourceGear.sqlite3 with a patched SQLite) | 2 packages | MIT / public domain (verify) | Removes the finding; extra package to vet and test on Windows |
| C. System.Data.SQLite | 1 package + native interop | Public domain (verify per build) | Different native packaging per platform; no advantage here |
| D. No SQLite in the app: ship the data as JSON (or generated file) and load in memory | none | n/a | No native code, no audit finding. Developer A's `JsonDtcDefinitionSource` already follows this pattern. Loses SQL search and in-place updates by DB file; search would be re-implemented in C# over a few thousand rows |
| E. LiteDB or another embedded store | 1 package | MIT | Abandons the existing SQLite schema and the Python tooling; rework without benefit |

## 5. Impact on the project
- Code affected if the decision is D: replace `SqliteVehicleDefinitionRepository` and the two DB readers with a
  JSON-backed repository; the Python tool would export `vehicle-definitions.json` (small change). Tests in
  `tests/VehicleData.Tests` that use the real schema would be rewritten.
- Code affected if A/B: none beyond csproj (B adds one reference, removes the suppression).
- Packaging: A/B add a native binary per RID to the desktop package; D adds none.

## 6. Recommendation (for the owner to accept or reject)
Short term: **D** if the dataset stays small and no dependency is wanted now (zero risk, ~1 day of work).
If SQL search and DB-file updates are wanted: **B**, after testing the replacement native library on Windows.
A as it stands is not recommended while the audit finding is unresolved.

## 7. Until a decision
- This branch is not to be merged; the PR is held as draft/blocked.
- No other dependency is added. The Python tooling is unaffected (standard library only).
