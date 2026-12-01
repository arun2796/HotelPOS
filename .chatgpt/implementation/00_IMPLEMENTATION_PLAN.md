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
9. **Phase I — Table -> Bill Letter -> Chair Seating (`HPOS-F008`)**
   - Data model & migration: `Order.BillLetter`, unique partial index `(TableId, BillLetter)` while open, `OrderChair` unique partial index while open, legacy `01A`..`01F` seat-code backfill without losing open orders or history.
   - API & SignalR: table list with bill letters (`Free` / `Mine` / `Locked`) and chair states, lock chairs to a letter (creating draft order), multi-waiter privacy (non-owners see locked state without order number/items/amounts), concurrency conflict (`"Chair N was just taken"`), `ChairStatusChanged(table, letter, chairs, status)`.
   - Pre-payment bill & printing: add `"Table: 01"`, `"Bill: A"`, `"Chairs: 1, 2"` lines, editable guests defaulting to chair count, optional chair-column setting (off by default), unchanged tax/rounding/invoice/discount math.
   - UI (Blazor + Desktop Admin): table selector, bill-letter row + `"Available bills for Table 01: ..."`, sketch-accurate 6-chair layout (`C1,C2` bottom; `C3` right; `C4,C5` top; `C6` left), `"Lock chairs ... - Bill ... - Table ..."`, admin chair-count lock guard.
   - Tests & evidence: full HPOS-F008 test matrix, regression suite, and updated implementation state/trackers.
10. **Phase J — Seating Label on All Documents (`HPOS-F009`)**
   - Single-source `SeatingLabel` (`Table`, `BillLetter`, `Chairs[]`) with `HeaderLine` (`"Table 01 - Bill A - Chairs 1,2"`), detail rows (`"Table: 01"`, `"Bill: A"`, `"Chairs: 1, 2"`), 58/80mm wrapping, and empty/hidden output for Takeaway/Delivery.
   - Persist seating snapshot (`BillLetter`, `ChairNumbersCsv`, `SeatingLabelSnapshot`) on `Bill` at payment/finalization so paid invoices & reprints keep the original label even after later table moves.
   - Apply consistently to Pre-Payment Bill, Final Tax Invoice, Paid Receipt, Reprints/Copies, KOTs (incl. `+ADD`), Split/Merge/Move bills, Orders list/detail/Add Items/Timeline, CSV/PDF reports/exports, and 58/80mm ESC/POS & PDF renderers.
11. **Phase K — Fixed Desktop Shell Layout (`Option B`)**
   - Fix `ShellView` sidebar to `196px` without collapse/expand width toggle (`ShellView.xaml`, `ShellView.xaml.cs`, `ShellViewModel.cs`) so the right workspace never shrinks or reflows, tighten top-bar search (`240px`) and `KpiTile` spacing/icon (`Themes/Controls.xaml`) so subtitles and `"Average order value"` fit without truncation.
12. **Phase L — Single-Screen Force Close Shift Modal (`WPF Desktop`)**
   - Redesign `ShiftCountPanelView.xaml` / `ShiftCountPanelView.xaml.cs` / `ShiftCountPanelViewModel.cs` / `DenominationSheetViewModel.cs` / `ShiftsViewModel.cs` for `ShiftCountMode.ForceClose`: fixed single-screen container (`MaxWidth=1140`, `MaxHeight=640`, no scroll), 4-card top summary strip (Cash/UPI/Card live diff badges + dark teal Total Bill Sales card using `Tokens.Light/Dark.xaml` teal tokens), 2-column Cash Notes/Coins without `₹2000` (`21px` rows, digits-only + select-all), UPI/Card `Match Expected` quick-fill, required reason + 4 one-tap pills, and pinned footer (`Clear all`, `Cancel`, `FORCE CLOSE`).
13. **Phase M — Mobile & Web Waiter UI Polish (`HotelPOS.Client.Shared` & `HotelPOS.Android`)**
   - Hide standalone right-side `Parcel` toggle on Dine-In in `OrderBuilderPage.razor`, lock `.shell` to `100dvh` with fixed top/bottom bars + smooth `.page` scrolling + safe-area/keyboard resize (`interactive-widget=resizes-content`), add phone-safe `sketch-6` chair grid responsive rules (`waiter.css`), and add tactile tap transitions / `touch-action: manipulation`.
14. **Phase N — Waiter Continue Order & Edit Order Removal (`HotelPOS.Contracts`, `Application`, `Client.Shared`, `Infrastructure`, `Desktop`)**
   - Remove `"Edit order"` completely from Waiter UI (`TableDetailsPage.razor`, `OrderBuilderPage.razor` `/edit` routes, `MyOrdersPage.razor`, and `WaiterApi.cs` `UpdateOrderAsync` / `ReplaceItemsAsync`).
   - Rename `"Add items"` to `"Continue order"` (green primary `"+"` action) appending only new items to the existing order/bill via `POST /api/orders/{id}/items` with per-item `order_type` (`"dine_in"` / `"parcel"`), `"Place order"` confirmation + in-flight double-tap guard, sequential KOT creation (`1055-2`, `1055-3`, ...), per-item `Dine-in`/`Parcel` indicators on Kitchen Display + KOT PDF/ESC-POS prints, and rebuild `HotelPOS.Android` Release APK.
