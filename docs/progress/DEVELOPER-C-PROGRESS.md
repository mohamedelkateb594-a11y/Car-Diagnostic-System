# Developer C — Progress (Desktop application & UI)

Last updated: 2026-12-21. Every claim below points to a merged PR or a test file in the repository. Nothing here is a claim about a real VCI or a real vehicle: no test has been run on either.

## How "done" is decided
- The PR was merged to `main`, and the GitHub Actions checks `build` and `build-and-test` (Windows) were green on the PR's last commit.
- Not yet done: manual verification on a Windows machine (see "Open items").
- Note: PRs #64 and #65 were merged within seconds of being opened; their checks finished green after the merge (#64: 05:19, #65: 05:30 on 2026-12-21).

## Developer C tasks (TASKS.md)
| Task | Status | Evidence |
| --- | --- | --- |
| C-101 WPF MVVM shell and navigation | Done | PR #10; `tests/Desktop.Tests/MainViewModelTests.cs`, `NavigationServiceTests.cs` |
| C-102 Adapter selection / connection screen | Done | PR #10; `tests/Diagnostic.Presentation.Tests/ConnectionViewModelTests.cs`; real VCI status screen is Developer A's PR #50 |
| C-103 Vehicle identity screen | Done | PR #10 (`VehicleViewModel`); vehicle selection and reference vehicle PRs #47, #48 |
| C-104 Scan results and DTC screens | Done | PR #10; DTC definitions #37; classification #39; freeze frame #42, #43; Clear DTC UI #45; multi-ECU #52 |
| C-105 Live Data screen and chart | Done | PR #10; `LiveDataViewModelTests.cs`; CSV export PR #64 |
| C-106 Arabic/English resources and RTL test | Done | PR #10; ECU Information #26; `tests/Desktop.Tests/LocalizationServiceTests.cs`; Arabic PDF test `WpfReportPdfRendererTests.cs`; saved language/theme PR #63 |
| C-107 Simulated report output | Done | HTML report PR #10; PDF PR #61; trouble-code CSV PR #65 |

## Beyond the original list (all merged)
- Data origin indicators on every screen: PR #56. Verification status of the data source: PR #58 (see "Open items").
- Live Data to CSV: PR #64. Trouble codes to CSV: PR #65. PDF report: PR #61. Remembered language and theme: PR #63.

## Decisions from Issue #3 (as implemented)
1. **Mock services:** provided by Developer A in the shared core (`SimulatedBackend`, mock adapters); the UI consumes them only through `IDiagnosticService` / `IVciAdapter` from DI. Results are marked `IsSimulated` and the UI shows a simulation badge. The UI has no local mock of its own.
2. **VCI discovery:** `DiscoverAsync` belongs to `IVciAdapter`. The connection screen discovers, lists `AdapterInfo`, and the user connects explicitly. An empty list or a failure is shown as a status message.
3. **Clear DTC:** added by Developer A (PR #36) behind explicit confirmation; the UI side is PR #45 and asks for confirmation before sending. It is not part of `IDiagnosticService`.

## Rules the UI follows
- Simulated data is always labelled as simulated, in every screen and in every exported file (HTML, PDF, CSV).
- A value the engine did not return is shown as unknown/empty, never replaced by a default.
- Nothing is described as verified on hardware: the default source reports a real device as "not verified".

## Known limitations
- PDF pages are images: text in the PDF cannot be selected or searched. A text-based PDF library has not been chosen (license check pending); the swap point is `IReportPdfRenderer`.
- CSV exports contain the readings/codes on screen (Live Data: the last 120 readings per parameter).
- Settings are stored per user in `%LOCALAPPDATA%\CarDiagnosticSystem\settings.json`.

## Open items
- **Manual Windows check, not done:** run the app; switch to Arabic and Dark, restart and confirm both are remembered; export Live Data and trouble codes to CSV and open them in Excel; save a PDF and check Arabic/RTL rendering.
- PR #58 (verification status): being brought up to date with `main`; see the PR for the CI result.
- PR #34 (vehicle selection with ECU Info): compared against #47 and #52; see the PR.
- Not touched, waiting for the project owner or a device: FND-001 to FND-003 (approvals), HW-201 to HW-205 (need a VCI device).
- No test has been run on a real VCI or a real vehicle.
