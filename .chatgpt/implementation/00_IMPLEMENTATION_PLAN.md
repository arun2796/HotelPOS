# HotelPOS Implementation Plan

**Repository:** `https://github.com/arun2796/HotelPOS.git` (`D:\New folder\HotelPOS`, product root `Restaurant_Pos/`)  
**Branch / Baseline:** `jeeva` @ `ba4442f` (audit baseline `b2fedaf8e5ebdf490ec56a1dc1fb98cf835dc65f` + `.chatgpt/audit/`)  
**Execution Started:** 2026-11-30  

## Phase Execution Order
1. **Phase A — Critical Audit Blockers**
   - `HPOS-001`: Diagnose and fix Windows ECDSA PKCS#8 import failures across `LicenseKeyCodec`, `UpdateManifestSignature`, `LicenseGeneratorCli`, and verify all licensing/update tests without weakening cryptography or regenerating vendor keys.
   - `HPOS-002`: Remediate `Microsoft.AspNetCore.Components.WebAssembly.Server` `10.0.13` (`NU1903` / `GHSA-g27p-qf6j-c96c`), align framework packages cleanly, review test-only `AngleSharp` `1.3.0`, and enforce high/critical vulnerability gating for release/production builds.
2. **Phase B — Platform Stability**
   - `HPOS-003`: Diagnose and fix the `ScreenRenderingTests.AllScreens_RenderWithoutXamlOrBindingErrors` 3-minute timeout; add per-screen timing/diagnostics and verify desktop resolutions/DPI.
   - `HPOS-004`: Fix `MainActivity.cs` and `BackgroundAlerts.cs` nullability and Android API-level warnings (`TypeSpecialUse` API 34+ vs `SupportedOSPlatformVersion` 26.0) and verify Android Debug/Release builds.
3. **Phase C — Waiter & Table Management**
   - `HPOS-F001`: Waiter dashboard **My Tables** showing only active tables owned by / assigned to the authenticated waiter across Desktop, Web, and Android, with live updates and reassignment support.
   - `HPOS-F003`: Desktop live **Order Overview** tab/view in `Tables` with single/multi/select-all selection, filters, server-calculated summary cards, and expandable order/item details.
4. **Phase D — Kitchen Workflow**
   - `HPOS-F002`: Desktop **Admin** read-only Kitchen Display monitoring mode (UI controls hidden/disabled and server-side authorization enforced, including bypassing any blanket Admin bypass).
   - `HPOS-F004`: Simplified mobile/shared kitchen flow (`New` → `Accept` directly into `Preparing` → `Ready` → waiter pickup confirmation → `Picked`), preserving legacy states/endpoints as needed.
5. **Phase E — Billing Correctness & Idempotency**
   - `HPOS-005` + `HPOS-F005`: Pre-payment persistent unpaid bill on `Request Bill` with parcel charges, portions, modifiers, discounts, CGST/SGST tax breakup, preview/print before settlement, and persisted idempotency key on bill requests.
6. **Phase F — Cash Shift Reconciliation**
   - `HPOS-F006`: Extend Desktop Cash Shift dashboard, shift-close dialog, X/Day-End/payment reconciliation reports, and PDF/Excel exports with Cash, UPI, Card, and other-method totals, refunds, net collections, and physical cash variance isolation.
7. **Phase G — Integration & UAT Verification**
   - Full solution build, full automated regression suite, scenarios A–H, cross-platform checks, screenshots/evidence logs, and final UAT / Production readiness reports.
8. **Phase H — Table -> Chair -> Order System (`HPOS-F007`)**
   - Step 1: EF Core / PostgreSQL data model (`Table`/`DiningTable` fields, `Chair`, `OrderChair` partial unique index, `OrderItem.ChairId`, `Reservation` chair numbers + waiting list, `TableJoin`, legacy seat migration) + seed (`A=4, B=5, C=6, D=4`, `E–H` disabled).
   - Step 2: API + SignalR (`ChairStatusChanged`, `OrderUpdated`, `TableJoined`, `ReservationChanged`) + table/chair concurrency & settlement release.
   - Step 3: `ChairPicker.razor`, `OrderBuilderPage.razor` header (`Table A - Chairs 1,3 - Order #33`) replacing legacy seat chips, Admin Table Setup UI.
   - Step 4: Table join/unjoin, order split (by chair/equal/items), merge, move, incremental KOT with chair numbers, void Manager PIN + `AuditLog`.
   - Step 5: Chair/table reservations, waiting list, configurable grace-time auto-release (`Reserved` purple).
   - Step 6: `FloorMap.razor` (`A 2/4`, running bill), order lock banner, offline reconnection barrier, turnover/serve/chair/waiter revenue reports, and full acceptance tests.
