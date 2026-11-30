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

## Web & Android (`HotelPOS.Client.Shared`)
- **Waiter (`HomePage.razor`, `TablesPage.razor`, `TableDetailsPage.razor`, `OrderBuilderPage.razor`, `ChairPicker.razor`, `FloorMap.razor`, `OfflineBanner.razor`):**
  - Added `My Tables` vs `All Tables` view and counters.
  - Replaced legacy seat chips (`01A`, `01B`...) on `OrderBuilderPage.razor` (`/app/tables/{table}/order/{orderId}/add`) with `ChairPicker.razor` (`Free` gray, `Occupied` teal, `Awaiting Bill` amber, `Cleaning` blue, `Reserved` purple; shapes adapted to count: `Rectangle` for 4/6, `Round` for 5, `Long` for 8+) and header `"Table A - Chairs 1,3 - Order #33"` (`HPOS-F007`).
  - Added live chair occupancy (`A 2/4`, `B 5/5`) and running bill totals on `TableCard.razor`, `FloorMap.razor`, and `HomePage.razor`; added read-only order edit-lock banner (`"Order in use by {WaiterName}"`) and `"Connection lost"` write barrier (`HPOS-F007`).
  - Added per-ticket `Confirm pickup` button on `Ready` tickets and `unpaid-bill-card` (`Pre-payment Bill #...`) with `Preview / Print bill`.
- **Kitchen (`KitchenPage.razor`, `CompletedPage.razor`, `StationPage.razor`, `TicketCard.razor`):**
  - Added Read-Only Monitoring mode for Admin sessions; simplified `New` ticket action to `Accept` (`/start`), replaced `Done` on `Ready` with `"Waiting for waiter pickup"`, and relabeled `Completed` as `"Picked"`.
- **Android (`HotelPOS.Android`):**
  - Updated `MainActivity`, `App.xaml.cs`, `BackgroundAlerts`, and `AndroidManifest.xml` for null safety and API 34+ foreground service compatibility.
