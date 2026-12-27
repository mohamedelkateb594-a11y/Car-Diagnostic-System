# Project Tasks & Delivery Plan

Statuses: `Todo`, `In Progress`, `Blocked`, `Review`, `Done`. Update status only with evidence in a PR or test report. Only the owner of a task confirms it as `Done`.

## Phase 0 — Foundation
- [ ] FND-001 Confirm target .NET version, Windows support and package compatibility. Owner: A+C.
  - **Review.** .NET 10 builds and tests on Linux [A-CI] and Windows [DESK-CI]. No recorded confirmation by the owners.
- [ ] FND-002 Review and approve architecture and dependency direction. Owner: A+B+C.
  - **Review.** `ARCHITECTURE.md` exists; no recorded approval.
- [ ] FND-003 Approve shared API contracts. Owner: A+B+C.
  - **Review.** Contract PR #1 is still open.
- [x] FND-004 Create solution/projects and CI build skeleton. Owner: A coordinates.
  - **Done.** `CarDiagnosticSystem.sln`, `.github/workflows/`; runs [A-CI], [DESK-CI], [DATA-CI].
- [x] FND-005 Add license/provenance schema for vehicle data. Owner: B.
  - **Done.** Closed by Developer B in #84. Evidence: `data/vehicle-definitions/schemas/vehicle-definitions.sql`; `test_every_row_has_source`, `RepositoryTests` [DATA-CI].

## Phase 1 — Mock-first OBD-II vertical slice
Simulated data only: nothing in this phase is verified on real hardware.

### Developer A
- [x] A-101 Define adapter abstractions and connection lifecycle.
  - **Done.** `ConnectionTests`, `VciSupervisorTests` [A-CI].
- [x] A-102 Implement Mock Adapter with deterministic responses.
  - **Done.** `MockVciTests`, `DiagnosticServiceTests` [A-CI]. The Mock CAN vehicle has a moving engine speed.
- [x] A-103 Implement OBD-II request/response parsing for agreed initial services.
  - **Done.** `Obd2ParserTests`, `Obd2FreezeFrameTests`, `Obd2MonitorStatusTests` [A-CI]. Permanent codes (0A) are excluded: the `4A` layout has no normative source and is not shown.
- [x] A-104 Implement read-only VIN/PID/DTC workflows where supported by the selected protocol profile.
  - **Done.** `DiagnosticServiceTests`, `MultiEcuTests`, `CliTests` [A-CI].
- [x] A-105 Add unit tests for parsing, timeout, disconnect and invalid response.
  - **Done.** `tests/Diagnostic.Protocols.Tests`, `ReliabilityTests`, `PermanentDtcAndEcuVinTests` [A-CI].

### Developer B
- [x] B-101 Design initial SQLite vehicle-definition schema.
  - **Done.** Closed by Developer B in #84. Evidence: `vehicle-definitions.sql`; `RepositoryTests`, `test_vehicle_db.py` [DATA-CI].
- [x] B-102 Add source/license/provenance metadata model.
  - **Done.** Closed by Developer B in #84. Evidence: `Source_has_license_date_and_verification`, `test_source_and_license_on_results` [DATA-CI].
- [x] B-103 Add small clearly labeled sample dataset.
  - **Done.** Closed by Developer B in #84. Evidence: `samples/sample_payload.json`; `test_samples_validate_and_are_labelled_sample` [DATA-CI].
- [x] B-104 Build import validation and duplicate detection.
  - **Done.** Closed by Developer B in #84. Evidence: `test_validation_errors`, `Conflicts` in `test_tools.py` [DATA-CI].
- [x] B-105 Add schema and import tests.
  - **Done.** Closed by Developer B in #84. Evidence: `tools/data-import/tests`, `tests/VehicleData.Tests` [DATA-CI].

B-101 to B-105: SQLite tooling in `tools/data-import` (tests run by VehicleData CI), samples in `data/vehicle-definitions`, runtime validation in `src/VehicleData` with tests in `tests/VehicleData.Tests`. The application reads the JSON definition file, not the SQLite database.

- [ ] B-106 (Issue #81) In-app vehicle data import: JSON, XLSX, CSV ZIP, CARPKG, preview, conflict policy, Arabic/English UI. Status: `Review`. Code in `src/VehicleData/Import`, `VehicleImportViewModel`, `VehicleImportView`; tests in `VehicleImportTests` and `ImportStringsTests`; see `docs/vehicle-data/IMPORT.md`.

### Developer C
Confirming that these tasks are implemented is the responsibility of their owner (Developer C). Existing tests alone do not close them.
- [ ] C-101 Create WPF MVVM shell and navigation.
  - **Review.** Tests found, to be confirmed by the task owner: `NavigationServiceTests`, `MainViewModelTests` [DESK-CI].
- [ ] C-102 Build adapter selection/connection screen using Mock.
  - **Review.** Tests found, to be confirmed by the task owner: `ConnectionViewModelTests` [A-CI].
- [ ] C-103 Build vehicle identity screen.
  - **Review.** Tests found, to be confirmed by the task owner: `ScreenViewModelTests` (VehicleViewModel) [A-CI].
- [ ] C-104 Build scan results and DTC screens using mock services.
  - **Review.** Tests found, to be confirmed by the task owner: `ScreenViewModelTests`, `DtcClassificationTests` [A-CI].
- [ ] C-105 Build Live Data screen and basic chart.
  - **In Progress.** `LiveDataViewModelTests` pass [A-CI]; the chart control (`Sparkline`) has no test.
- [ ] C-106 Add Arabic/English resource files and RTL test.
  - **Review.** Tests found, to be confirmed by the task owner: `LocalizationServiceTests.Use_Arabic_SetsRightToLeftAndReturnsLoadedString` [DESK-CI].
- [ ] C-107 Add simulated PDF/report output.
  - **Review.** Tests found, to be confirmed by the task owner: `PdfDocumentWriterTests`, `ReportsViewModelPdfTests` [A-CI]; `WpfReportPdfRendererTests` [DESK-CI].

## Phase 2 — First real hardware integration
- [ ] HW-201 Record exact VCI make/model/firmware and available SDK/driver.
  - **Blocked.** No VCI has been chosen.
- [ ] HW-202 Verify license and Windows compatibility.
  - **Blocked.** Needs HW-201.
- [ ] HW-203 Implement one hardware adapter behind IVciAdapter.
  - **In Progress.** J2534, SocketCAN and SLCAN paths pass fake-device tests (`J2534Tests`, `SlcanIntegrationTests`, `CliBitrateTests`) [A-CI]. None has run against a device.
- [ ] HW-204 Test on a known-safe supported vehicle and document results.
  - **Blocked.** Needs a VCI and a vehicle.
- [ ] HW-205 Compare real adapter behavior with Mock contract.
  - **Blocked.** Needs HW-204.

## Phase 3 — Coverage expansion
- [ ] COV-301 Add vehicle definitions with verified provenance.
  - **In Progress.** Status of the data itself is owned by Developer B; no completion evidence recorded here.
- [ ] COV-302 Add supported ECU discovery profiles where legally sourced.
  - **Todo.** No sourced profile.
- [ ] COV-303 Add ISO-TP/CAN capabilities required by tested vehicles.
  - **Blocked.** ISO-TP and 11/29-bit addressing pass simulated tests [A-CI]; no vehicle has been tested.
- [ ] COV-304 Add UDS read services only for documented/applicable profiles.
  - **In Progress.** Read-only 22, 19 01/02, 3E 00 pass simulated tests (`UdsEcuReaderTests`, `CliTests`) [A-CI]; no vehicle profile says where they apply.
- [ ] COV-305 Publish coverage matrix and limitations.
  - **Review.** Tests found, to be confirmed by the task owner: `docs/vehicle-data`; `CoverageDocumentTests` [DATA-CI].

## Phase 4 — Service functions
- [ ] SVC-401 Define per-function applicability and preconditions.
  - **In Progress.** Clear DTC is not sent while the ECU reports a speed above zero (#83, `ClearPreconditionTests`). The other functions have no definition.
- [ ] SVC-402 Add explicit confirmation and audit/reporting.
  - **Review.** Clear DTC requires confirmation and is audited (#82, `ServiceAuditTests`, `ClearDtcCommandTests`). The desktop writes them to `service-audit.log` next to the vehicle data.
- [ ] SVC-403 Test each service function on documented supported combinations.
  - **Blocked.** Needs hardware and documented combinations.

## Phase 5 — Advanced functions (separate approval)
- [ ] ADV-501 Safety and threat review for Active Tests.
  - **Todo.** Not started.
- [ ] ADV-502 Safety and applicability review for Coding/Adaptation.
  - **Todo.** Not started.
- [ ] ADV-503 OEM-authorized integration assessment for ECU programming.
  - **Todo.** Not started.
No advanced task starts without written project-owner approval.

[A-CI]: https://github.com/mohamedelkateb594-a11y/Car-Diagnostic-System/actions/runs/51336576603 (PR #76, commit ec37557; latest runs: https://github.com/mohamedelkateb594-a11y/Car-Diagnostic-System/pull/76/checks)
[DESK-CI]: https://github.com/mohamedelkateb594-a11y/Car-Diagnostic-System/actions/runs/51255054948
[DATA-CI]: https://github.com/mohamedelkateb594-a11y/Car-Diagnostic-System/actions/runs/51081515759

## Release gates
- Build succeeds from clean checkout.
- Automated tests pass.
- No unlicensed datasets or secrets.
- Mock mode is visibly labeled.
- Compatibility matrix and known limitations are published.
- Hardware claims are backed by recorded tests.
