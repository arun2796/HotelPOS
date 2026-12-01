# UI / UX Changelog

## Desktop (WPF)
- **Waiter & Overview (`DashboardView`, `TableMapView`, `TableOrderOverviewViewModel`):**
  - Added `My Tables` panel on Waiter `DashboardView` and `My Tables` + `Order Overview` mode tabs inside `TableMapView`.
  - Updated `MyTables` `DataGrid` in both `TableMapView.xaml` and `DashboardView.xaml` to use `HorizontalScrollBarVisibility="Auto"` and responsive proportional widths (`MinWidth`) to eliminate column clipping at `1280x720` and `1366x768@120`.
- **Kitchen Display (`KitchenDisplayView`, `CompletedOrdersView`):**
  - Added visible **Read-Only Monitoring** banner for Admin sessions (and Admin terminals even for multi-role accounts); hid all mutation actions (`Accept`, `Ready`, `Recall`, `Done`).
  - Simplified active `New` ticket action to single `Accept` (`/start`, `New -> Preparing`); replaced `Done` on `Ready` tickets with `"Waiting for waiter pickup"` status text; relabeled `Completed` status to `"Picked"`.
- **Table Details (`TableDetailsView`):**
  - Added per-ticket `Confirm pickup` button for `Ready` tickets (`HPOS-F004`).
  - Added pre-payment unpaid bill breakdown (subtotal, parcel/packaging, GST, round off, grand total, outstanding) and **`Preview bill` / `Print bill`** buttons wired to `IDocumentPrinter` (`HPOS-F005`).
- **Cash & Day-End (`ShiftsView`, `ShiftReportPanelView`, `ShiftCountPanelView`, `ShiftBarViewModel`, `DayEndViewModel`, `ShiftReportLayout`):**
  - Added Day KPI strip and `Cash`, `UPI`, `Card`, `Total` columns to `ShiftsView` with `HorizontalScrollBarVisibility="Auto"` and tuned `MinWidth` so all columns display without truncation at `1280x720@96`.
  - Added optional `UPI Reconciled` and `Card Reconciled` inputs in `ShiftCountPanelView` / `ShiftBarViewModel` and variance/method breakdown in `ShiftReportPanelView` and ESC/POS `ShiftReportLayout`.
  - Updated `DayEndViewModel` shift summary lines with Cash / UPI / Card breakdown.
- **Admin Roles (`RolesViewModel`):**
  - Added `Permissions.KitchenView` to `GetStandardPermissionDefinitions()` so it is visible and preserved on save.
- **Printing (`EscPosRenderer`, `QuestPdfRenderer`):**
  - Renders `"PRE-PAYMENT BILL"` and `"Bill #{BillNumber} (Payment Pending)"` when `InvoiceNumber` is null (`HPOS-F005`).
  - Renders formatted KOT header `"Table A - Chairs 1,3 - Order #33 - Waiter"` when chair numbers exist (`HPOS-F007`).
- **Admin Table Setup (`TablesView`, `TablesViewModel`):**
  - Added `Chairs (1-12)` (`TotalChairCount`), `SortOrder`, section hints (`AC`, `Non-AC`, `Terrace...`), and UI + server-side lock blocking chair count changes or deactivation while any chair is occupied (`HPOS-F007`).
- **Shell & Dashboard KPI Tiles (`ShellView`, `ShellViewModel`, `Themes/Controls.xaml` — `Phase K` / Option B, 2026-12-01):**
  - Replaced the collapsible `240px`/`64px` sidebar toggle and width animation with a fixed `196px` sidebar (`ShellView.xaml`, `ShellView.xaml.cs`, `ShellViewModel.cs`) so the right workspace never shifts or shrinks across window sizes.
  - Narrowed top-bar search box from `300px` to `240px` (`ShellView.xaml`) and tightened `KpiTile` padding (`12,14`), margin (`0,0,12,14`), and icon box (`34x34`) in `Themes/Controls.xaml` so header captions and KPI labels (`"Average order value"`) fit without truncation.
- **Force Close Shift Modal (`ShiftCountPanelView`, `ShiftCountPanelViewModel`, `DenominationSheetViewModel`, `ShiftsViewModel`, `ShiftsView` — `Phase L`, 2026-12-01):**
  - Replaced the scrollable Force Close dialog body with a single-screen fluid-width layout (`HorizontalAlignment=Stretch`, `MaxWidth=1140`, `Padding=10,8`, zero `ScrollViewer`) verified with zero clipping at both `1366x768@125%` (`1092x614` with Trial banner) and `1920x1080`.
  - Added 4-card top summary strip (Cash with Bills + float breakdown, UPI, Card with live `Pending` / `Matched ₹0.00` / `Short` / `Excess` badges in Indian `₹` grouping, and dark-teal Total Bill Sales card with settled bill count using new `Brush.TealDeep*` tokens in `Tokens.Light/Dark.xaml`).
  - Excluded obsolete `₹2000` note in `DenominationSheetViewModel`; added 2-column Cash Notes (`₹500`..`₹10`) & Cash Coins (`₹20`..`₹1`) with `21px` rows, digits-only + select-all on focus, and `Counted cash total`; added `Match Expected` buttons for UPI/Card, required reason input + 4 selectable pills, `Clear all`, `"Enter a reason to enable"` hint, and disabled `FORCE CLOSE` until reason is non-empty.

## Web & Android (`HotelPOS.Client.Shared`)
- **Waiter (`HomePage.razor`, `TablesPage.razor`, `TableDetailsPage.razor`, `OrderBuilderPage.razor`, `MyOrdersPage.razor`, `OrderLine.razor`, `CartLineRow.razor`, `ChairPicker.razor`, `FloorMap.razor`, `OfflineBanner.razor`):**
  - Removed `"Edit order"` completely from Waiter Order Details (`TableDetailsPage.razor`), `/edit` routes from `OrderBuilderPage.razor`, edit-resume links from `MyOrdersPage.razor`, and `UpdateOrderAsync` / `ReplaceItemsAsync` from `WaiterApi.cs` (`Phase N`, 2026-12-01).
  - Renamed `"Add items"` to `"Continue order"` (keeping the green primary `"+"` action button) and updated `OrderBuilderPage.razor` append flow to show only newly added items with a per-item `Dine-in` / `Parcel` segmented control, `"New items total"` summary, `"Place order"` confirmation button with in-flight double-tap guard, and return navigation to Order Details.
  - Added per-item `Dine-in` / `Parcel` indicators on `OrderLine.razor`, `CartLineRow.razor`, `TicketCard.razor`, `TicketDetailPane.razor`, `QuestPdfRenderer.cs`, and `EscPosRenderer.cs`.
  - Hid the standalone right-side `Parcel` toggle (`data-testid="parcel-toggle"`) in `OrderBuilderPage.razor` whenever `OrderType.DineIn` is selected (`_orderType != OrderType.DineIn`), keeping it only for Takeaway/Delivery (shared across Web and Android).
  - Updated `app.css` and `waiter.css` (`Phase M`, 2026-12-01): pinned `.topbar` and `.bottomnav` inside a `100dvh` `.shell` (`overscroll-behavior: none`), made `.page` the smooth touch-scrollable body (`-webkit-overflow-scrolling: touch`, `overscroll-behavior-y: contain`, `scroll-behavior: smooth`), anchored `.cart` cleanly at `bottom: 0`, added smooth `.sheet` entrance animation + tactile press transitions + `touch-action: manipulation`, and added `< 600px` phone sizing for `.chair-grid.sketch-6` so all 6 chairs fit narrow Android screens without horizontal overflow.
  - Added `My Tables` vs `All Tables` view and counters.
  - Replaced legacy seat chips (`01A`, `01B`...) on `OrderBuilderPage.razor` (`/app/tables/{table}/order/{orderId}/add`) with `ChairPicker.razor` (`Free` gray, `Occupied` teal, `Awaiting Bill` amber, `Cleaning` blue, `Reserved` purple; shapes adapted to count: `Rectangle` for 4/6, `Round` for 5, `Long` for 8+) and header `"Table A - Chairs 1,3 - Order #33"` (`HPOS-F007`).
  - Added live chair occupancy (`A 2/4`, `B 5/5`) and running bill totals on `TableCard.razor`, `FloorMap.razor`, and `HomePage.razor`; added read-only order edit-lock banner (`"Order in use by {WaiterName}"`) and `"Connection lost"` write barrier (`HPOS-F007`).
  - Added per-ticket `Confirm pickup` button on `Ready` tickets and `unpaid-bill-card` (`Pre-payment Bill #...`) with `Preview / Print bill`.
- **Kitchen (`KitchenPage.razor`, `CompletedPage.razor`, `StationPage.razor`, `TicketCard.razor`):**
  - Added Read-Only Monitoring mode for Admin sessions; simplified `New` ticket action to `Accept` (`/start`), replaced `Done` on `Ready` with `"Waiting for waiter pickup"`, and relabeled `Completed` as `"Picked"`.
- **Android (`HotelPOS.Android`):**
  - Updated `MainActivity`, `App.xaml.cs`, `BackgroundAlerts`, and `AndroidManifest.xml` for null safety and API 34+ foreground service compatibility.
