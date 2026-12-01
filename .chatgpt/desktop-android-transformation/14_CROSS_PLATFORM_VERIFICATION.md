# 14 Cross-Platform Verification (Phase 9)

Final automated regression on the Phase 9 code, 2026-12-02, Debug build, local PostgreSQL, one PC. Evidence: `evidence/p9-*.log`.

| Suite | Result | Notes |
|---|---|---|
| Domain.Tests | **451 / 451** | includes 7 000 seeded random bills |
| Application.Tests | **358 / 358** | 8 m 56 s |
| Api.Tests | **269 / 269** (re-run alone: 2 m 19 s) | first parallel run: 1 failure, see below |
| Client.Tests (shared Android UI, bUnit) | **297 / 297** | |
| Desktop.Tests (WPF) | **542 passed, 2 skipped** (re-run alone: 3 m 39 s) | the 2 skips need a live server |
| Android `dotnet build -c Debug` | **0 warnings, 0 errors** | after the last source change (`MauiClientHost`) |
| Package advisories (`dotnet list … --vulnerable --include-transitive`) | only `AngleSharp 1.3.0`, Moderate, test project only | no shipped package affected |
| **Total** | **1 917 passed, 2 skipped, 0 failed** | |

## What the first parallel run taught
The first Phase 9 run executed the suites two at a time to save time and produced 2 failures. Both were removed at the cause, then the suites passed alone:
1. `Phase27ApiTests.StockLedger…` failed because **my own new race test** (Phase 8) booked 14 free tables in the class's shared database. Moved to its own class with its own database (`StockRaceApiTests`).
2. `ScreenRenderingTests.AllScreens_RenderWithoutXamlOrBindingErrors` hit its 180 s limit while the Application suite was using the CPU. It passes in 2–3.5 min when run alone. **Treat it as load-sensitive**: run the Desktop suite on an otherwise idle machine.

## Cross-platform consistency checks that exist
| Check | Test |
|---|---|
| Colour/spacing tokens identical on WPF and Razor | `WebTokenContractTests` |
| Same API permissions for every client | `AuthorizationMatrixTests` (+ `authorization-matrix.txt`) |
| Every role sees the same stock counts at every step | `StockAcceptanceApiTests.TheClientsScenario_IdliBiryaniGrill_…` |
| Table/chair/bill-letter state consistent across waiters and cashier | `TableBillLetterChairSeatingTests`, `TableChairOrderAcceptanceTests` |
| Seating label on KOT / pre-payment bill / invoice / receipt | `SeatingLabelDocumentsTests`, `PrePaymentBillRenderingTests` |

## Not verified (no hardware or runner available)
- A real Windows terminal talking to a real Android phone/tablet over Wi-Fi at the same time (all multi-client tests run in one process against an in-memory test server and one PostgreSQL).
- Physical devices, Android WebView rendering, touch input, rotation on a device, on-screen keyboard, background alerts.
- The GitHub Actions workflow (`.github/workflows/ci.yml`) has never run.
- Installers and the APK were **not built** (owner instruction); see 15 and 16.
