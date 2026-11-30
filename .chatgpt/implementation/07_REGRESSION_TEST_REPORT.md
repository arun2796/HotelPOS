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
