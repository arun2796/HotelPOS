# 13 Regression Test Report
## Baseline @ `8a758a1` (before any change)
Evidence: `evidence/baseline-test.utf8.log`, `evidence/api-baseline.log`, `evidence/trx/*.trx`.
| Suite | Passed | Failed | Notes |
|---|---|---|---|
| Domain.Tests | 448 | 0 | |
| Client.Tests | 268 | 0 | bUnit; AngleSharp 1.3.0 moderate advisory (test-only) |
| Api.Tests | 265 | 2 | BL-1, BL-2 (see 05). In the parallel sln run 44 failed — contention, not reproducible |
| Application.Tests | pending | | first run hung >10 min |
| Desktop.Tests | pending | | WPF `wpftmp` InitializeComponent errors seen in sln-level build (known glitch per memory) |

## Phase 2 gate (Web/PWA removal) — 2026-12-01, Debug
Evidence: `evidence/p2-api.log`, `p2-client.log`, `p2-android-build.log`.
| Check | Result |
|---|---|
| `dotnet build src/HotelPOS.Android -c Debug` | 0 warnings, 0 errors |
| `dotnet build src/HotelPOS.Desktop` + `tests/HotelPOS.Desktop.Tests` | succeeded (Desktop tests not re-run: no Web dependency, source unchanged) |
| Client.Tests (shared Android UI) | 268/268 pass |
| Api.Tests | 262/263 pass; `OrdersApiTests.CreateSubmitAppendCancel_PublishesEveryEventToOtherTerminals` failed once under full-suite load (SignalR events missing) and passed 3/3 in isolation → **FLK-1**, carried to Phase 3 (missed real-time events) |
| Api.Tests count 267 → 263 | −6 `WebAuthTests`, −1 `AppRoutes` theory data replaced; +2 `TheBrowserCookieSignInEndpoints_AreGone`, hosting guard now 9 cases |
| `dotnet list package --vulnerable --include-transitive` | only `AngleSharp 1.3.0` (Moderate, test-only `Client.Tests`); no src/tools advisories |
| grep `HotelPOS.Web|WebAssembly|UseBlazorFramework|CookieSessionTransport|auth/web` in src/tests/tools | only 2 historical comments (ShellServices.cs, WebUiFixTests.cs) + intentional guard tests |

### Baseline defects resolved in Phase 2
- **BL-1** fixed: `TableChairOrderAcceptanceTests` now expects `Table A - Bill A - Chairs 1,3 - Order #n` (current `/api/print/kot` format).
- **BL-2** root cause found: `BackupService.Gate` is a process-wide static (correct in production); parallel test hosts collided → "A backup is already running" → Day End 422 (Scenario H) and a cascade of `ObjectDisposedException` in `CashApiTests`. Fixed in tests by `[Collection(BackupCollection.Name)]` on the 5 Day-End/backup classes (`Support/BackupCollection.cs`). No product change.
- Stale-build trap: `src/HotelPOS.Api/bin/**/*.staticwebassets.*.json` still pointed at `src/HotelPOS.Web/wwwroot` after removal (all tests failed with `DirectoryNotFoundException`). Cleaned the ignored bin/obj outputs; a fresh clone is unaffected.

## Phase 3 gate — 2026-12-02, Debug (suites run one after another)
Evidence: `evidence/p3-api-run1.log`, `p3-api-run2.log`, `p3-client.log`.
| Suite | Result |
|---|---|
| Api.Tests | **268/268**, twice in a row (before: 262/263 with FLK-1, and random 8–44 failures from ENV-2) |
| Client.Tests | 290/290 (268 + 22 `ServerAddressTests`) |
| Desktop.Tests | 515 passed, 2 skipped (508 + 7 `ApiUrl` cases) |
| Application.Tests | `BillingTests` 20/20 (new RequestBill ownership test); full suite not re-run since baseline 351/351 |
| Android | Debug build 0 warnings / 0 errors (after the `ServerAddress` move) |

## Phase 5 gate — 2026-12-02, Debug
Evidence: `evidence/p5-matrix-run{1..5}.log`, `p5-desktop-full.log`.
| Suite | Result |
|---|---|
| Desktop.Tests (full) | **542 passed, 2 skipped, 0 failed** (was 515 after Phase 3; +10 new matrix sizes, +1 LayoutAudit negative control, +12 cashier-pane cases, +4 top-bar search cases) |
| Render matrix | 13/13 sizes pass, run progression: run2 2 fails (audit bug fixed via negative control), run3/4 genuine overflow found (L-1, L-2), run5 clean |

## Phase 6 gate — 2026-12-02, Debug
Evidence: `evidence/layout-audit-run3.json` (176 runs, 0 hard findings), `p6-client.log`.
Client.Tests **297/297** (290 + 7 `LayoutExport_*`), Android Debug build 0 warnings / 0 errors. Layout audit progression: run1 6 findings, run2 4, run3 0.

## Phases 7 + 8 gate — 2026-12-02, Debug
Evidence: `evidence/p7-app-full.log`; Domain/Api runs in the session.
| Suite | Result |
|---|---|
| Application.Tests (full) | **358/358** (351 + 6 `StockRulesTests` + 1 RequestBill ownership), 7 m 44 s |
| Domain.Tests (full) | **451/451** (448 + 3 `BillCalculatorInvariantTests`, 5 000 + 2 000 seeded random bills) |
| Api.Tests | `Phase27ApiTests` 9/9 incl. new 14-captain race (4 extra consecutive passes); full Api suite re-run scheduled for Phase 9 |

## Phase 9 gate — 2026-12-02 (details and lessons in `14_CROSS_PLATFORM_VERIFICATION.md`)
Domain 451, Application 358, Api 269, Client 297, Desktop 542 (+2 skipped) = **1 917 passed, 0 failed**; Android Debug build 0/0; only a Moderate test-only advisory. Two failures in a two-suites-at-a-time run were a test-isolation mistake of mine (race test moved to `StockRaceApiTests`) and a CPU-load timeout of the 3-minute WPF render test (passes alone).
