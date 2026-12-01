# Regression Test Report

- **Date:** 2026-11-30
- **Configuration:** `Release` (`-c Release --no-build`)
- **Database:** Local PostgreSQL on port `2818` (`HOTELPOS_TEST_POSTGRES`)
- **Logs Directory:** `.chatgpt/implementation/evidence/`

## Summary Results (Post-Final-Edit)

| Test Project | Passed | Failed | Skipped | Total | Evidence Log |
|---|---:|---:|---:|---:|---|
| `HotelPOS.Domain.Tests` | 448 | 0 | 0 | 448 | `evidence/test_HotelPOS.Domain.Tests.log` |
| `HotelPOS.Application.Tests` | 350 | 0 | 0 | 350 | `evidence/test_HotelPOS.Application.Tests.log` |
| `HotelPOS.Client.Tests` | 267 | 0 | 0 | 267 | `evidence/test_HotelPOS.Client.Tests.log` |
| `HotelPOS.Desktop.Tests` | 506 | 0 | 2 | 508 | `evidence/test_HotelPOS.Desktop.Tests.log` |
| `HotelPOS.Api.Tests` | 262 | 0 | 0 | 262 | `evidence/test_HotelPOS.Api.Tests.log` |
| **Total** | **1833** | **0** | **2** | **1835** | |

*(Note: `HotelPOS.Api.Tests` was run with `-- xUnit.MaxParallelThreads=2` to prevent local PostgreSQL connection/stream saturation during concurrent EF Core `MigrateAsync` fixture startups.)*

## Baseline Comparison
- **Audited Baseline (2026-11-29):** `1783` passed, `19` failed (`18` CNG ECDSA + `1` WPF rendering timeout), `2` skipped.
- **Current (2026-11-30):** **`1833` passed, `0` failed, `2` skipped** (`+50` net passing tests).

## Skipped Tests (Unchanged from Baseline)
1. `HotelPOS.Desktop.Tests.EndToEnd.ConnectionResilienceTests.ServerOutage_ClientReportsIt_ReconnectsAutomatically_AndResyncs` (requires live external API process)
2. `HotelPOS.Desktop.Tests.Rendering.LiveFlowScreenshots.CashierAndAdminFlow_AgainstTheRunningApi` (requires live running API)

## Scenarios A–H Regression Coverage Added
- **Scenario A (`FloorOverviewApiTests`, `WaiterMyTablesTests`, `TableOverviewAndMyTablesTests`):** Authenticated waiter `My Tables` isolation, order transfer dashboard updates, settled/released removal, and server-side `OrderOverview` totals without double-counting.
- **Scenario B & C (`KitchenMonitoringAndPickupApiTests`, `AdminMonitoringAndPickupTests`):** Admin read-only Kitchen monitoring (UI + `403` API enforcement), `New -> Preparing` single `Accept`, `Ready -> Completed` (`Picked`) waiter-only pickup confirmation, and Kitchen/Admin `/pickup` & `/complete` `403` enforcement.
- **Scenario D & E (`PrePaymentBillingAndIdempotencyApiTests`, `PrePaymentBillRenderingTests`):** Pre-payment bill breakdown & `PRE-PAYMENT BILL` (no `TAX INVOICE` / `InvoiceNumber`), Desktop `TableDetailsViewModel` `PreviewPrePaymentBill` / `PrintPrePaymentBill` invocation, committed-but-unacked recovery, payload-mismatch rejection, 5-way parallel `Task.WhenAll` concurrent bill requests, and fresh host restart (`WithWebHostBuilder`) recovery.
- **Scenario F & G (`ShiftReconciliationApiTests`, `ShiftReconciliationViewModelTests`, `DashboardViewModelTests`):** Mixed Cash/UPI/Card payments, UPI refund excluding physical cash drawer, shift close UPI/Card variances, X/Z report totals, and Manager Dashboard `Payments today` Cash/UPI/Card net breakdown.
- **Scenario H (`FullBusinessDayScenarioTests`):** Full end-to-end business day from shift open -> order -> `My Tables` -> Admin KDS read-only check -> Kitchen start/ready -> Waiter pickup -> pre-payment bill + idempotent retry -> mixed Cash/UPI/Card settlement -> X/Z shift close -> Day-End precheck/close & sales/payments reports.
- **`HPOS-F007` (`TableChairOrderAcceptanceTests`, `WaiterScreensTests`, `AuthorizationMatrixTests`, `ScreenRenderingTests`):** Seeded tables (`A=4, B=5, C=6, D=4`, `E-H` disabled), 5/6/8-chair `ChairPicker.razor` shapes & header `"Table A - Chairs 1,3 - Order #33"`, SignalR `ChairStatusChanged`, separate Chair-2 party order, concurrent chair conflict (`409`), selective chair release on settle, occupied chair-count/disable blocking, join/unjoin open-order guard, split by chair & equal-share decimal sum preservation, order lock (`"Order in use by ..."`), `"Connection lost"` banner, waitlist + grace-time auto-release, and `/api/reports/floor-performance`.

## Incremental Verification (2026-12-01)
- **Phase N (`HotelPOS.Client.Tests`, Debug, post-final-edit):** `268` passed, `0` failed, `0` skipped (updated action-list, held-tab, portion-append, and composer tests; added `Details_HidesEditOrder_AndShowsContinueOrderPrimaryAction` and `Builder_ContinueOrder_PerItemDineInOrParcel_DisablesPlaceOrderWhileSending_AndAppendsWithOrderType`).
- **Phase N (`HotelPOS.Desktop.Tests`, Release `net10.0-windows`, `--filter "EscPosRendererTests"`, post-final-edit):** `11` passed, `0` failed, `0` skipped. *(Full Debug Desktop build skipped because Debug `HotelPOS.Desktop` process PID 13048 held locks on `bin\Debug\net10.0-windows`.)*
- **Phase N (`HotelPOS.Application.Tests`, Release, `--filter "Orders|Kitchen|Billing|Print"`, post-final-edit against PostgreSQL 2818):** `96` passed, `0` failed, `0` skipped (includes new `OrderTests.AppendItems_WithPerItemOrderType_CreatesSequentialKotAndUpdatesTotals`).
- **Phase N (`HotelPOS.Api.Tests`, Release, `--filter "OrdersApiTests|PrintApiTests|SeatingLabelDocumentsTests|KitchenApiTests|BillingApiTests"`, post-final-edit against PostgreSQL 2818):** `46` passed, `0` failed, `0` skipped.
- **Phase N (`HotelPOS.Android`, `dotnet publish -c Release -f net10.0-android`):** Build & publish succeeded (exit code `0`) producing signed APK at `Restaurant_Pos\src\HotelPOS.Android\bin\Release\net10.0-android\publish\com.hotelpos.staff-Signed.apk`.
- **Phase M (`HotelPOS.Client.Tests`, Debug, prior edit):** `267` passed, `0` failed, `0` skipped after hiding Dine-In `parcel-toggle`, fixing `100dvh` shell + smooth scroll/animations, and tightening phone `sketch-6` chair grid (`OrderBuilderPage.razor`, `app.css`, `waiter.css`, `HotelPOS.Android/wwwroot/index.html`).
- **Phase L (`HotelPOS.Desktop.Tests`, Debug `net10.0-windows`, post-final-edit):** `508` passed, `0` failed, `2` skipped (`ConnectionResilienceTests.ServerOutage_ClientReportsIt_ReconnectsAutomatically_AndResyncs`, `LiveFlowScreenshots.CashierAndAdminFlow_AgainstTheRunningApi`). Added `CashViewModelTests.ForceClosePanel_ComputesLiveSummary_Excludes2000_AndFitsWithoutScrolling` and rendered Force Close modal PNG checks at `1092x614@120` (`1366x768@125%` below Trial banner) and `1920x1080` in `ScreenRenderingTests`, plus `ThemeTokenContractTests`.
- **Phase K (`HotelPOS.Desktop.Tests`, Debug `net10.0-windows`, prior edit):** `507` passed, `0` failed, `2` skipped.
- **Installer handover path fix (`bcefb92`, `configure-server.ps1`):** Verified `0` PowerShell parser errors and clean read/delete of `C:\Users\JEEVAJ~1\AppData\Local\Temp\...\hotelpos-install.json` with `$PWD = "C:\Users\Jeeva J\Downloads"`.
- **Release Domain tests (`HotelPOS.Domain.Tests`, `-c Release`):** `448` passed, `0` failed, `0` skipped. *(Full `HotelPOS.Api.Tests` solution run with `HOTELPOS_TEST_POSTGRES` password and live Desktop visual UAT remain outside this targeted check.)*
