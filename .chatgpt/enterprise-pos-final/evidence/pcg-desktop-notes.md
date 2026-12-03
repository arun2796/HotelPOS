# pcg-desktop notes (branch feature/c-desktop, Windows desktop UI code completion)

Scope: `Restaurant_Pos/src/HotelPOS.Desktop` only; no migrations; no tests written or run. Everything below is **Coded (untested)**: build checked only, no screenshot, no app run.

## Commits (on top of e865c0a)

| Commit | What |
|---|---|
| f3e68d4 | Phase 13 gaps: reduced motion for progress bar and busy overlay, high-contrast tokens (`Tokens.HighContrast.xaml`, `ThemeService`), StatusChip on table tiles, legend and device live pill |
| 29747fc | Refunds and Shift tabs inside the cashier workspace; stacked layout chosen before the first measure |
| 8c01953 | Editor overlay drawer below 1200 DIP; specific DataPage empty states; DataPage on audit log, day-end history, shifts, print log |
| 1d55715 | Day-end exceptions, adjustments and bridge cards; Outstanding screen; force-close other-method boxes; reversal rows skip the receipt banner; tolerant decimal parsing in count boxes |
| 8f3b743 | Pickup kind, amendment history and ticket detail in the Completed list; waiter home in-the-kitchen list and pickup history |
| 821c5b0 | Cashier kitchen-event strip + live refresh, Ready counter food notice opens Hand over, no-kitchen badge on builder tiles, KDS flash for uncollected tickets |
| 0c676cf | PageHeader on Sections, Categories, Taxes, Stations; unused `ShiftBarView` and `DeviceStatusCard` removed |
| (this commit) | PageHeader on Devices, Backup, Roles headers; these notes |

## Gaps closed (Coded, untested)

- P13 UIX-012/013: reduced motion (progress bar, BusyOverlay), high-contrast tokens, StatusChip on table tiles / legend / device live pill.
- P14 Refunds tab and Shift tab inside the cashier workspace.
- P14 side editor becomes an overlay drawer below 1200 DIP (Sections, Categories, Taxes, Stations, Users, Customers etc. via `EditorDrawer.Enabled`).
- P14 first stacked cashier frame no longer uses wide columns for one layout pass.
- P14 UIX-010 DataPage now on: audit log, day-end history, shifts, print log (plus the 20 earlier ones); specific empty texts.
- P14 PageHeader on Sections, Categories, Taxes, Stations, Devices, Backup, Roles.
- P14 `ShiftBarView` / `DeviceStatusCard` removed (were unused).
- P10/P14/P18 day-end exceptions for no-shift payments, adjustments card, day-end bridge card, Outstanding report screen (`Modules/Reports/Outstanding*`).
- P14 force-close reconciliation panel has other-method boxes; count boxes parse plain decimals in current and invariant culture.
- P10 a reversal row no longer triggers the "receipt not printed" banner.
- P7/P8 Completed list shows pickup kind and amendment history; waiter home shows in-the-kitchen list and pickup history (held orders).
- P8/P9 cashier kitchen-event strip, cashier refresh on order/ticket events, Ready counter food notice, no-kitchen badge in builder tiles, KDS flash for uncollected tickets.
- P9 Quick bill (button + `OrderBuilderContext.QuickBill`), P7 Frequent and Favourites chips already existed before this run (checked in code, nothing to do).
- P10 cashier UI for payment reversal / line discount / void with Restock-Waste choice exist in `BillDetailViewModel` and `ClosedBillsViewModel` (checked).

## Gaps not reached

- DataPage on Users, Devices, Active orders, Kitchen stock (they already own empty/busy handling inline, so a swap gains little), Denominations (editable grid), Dashboard and Table map widgets (excluded), Gst hub, Reports, Import error grid.
- PageHeader on toolbars that mix search/filters with the primary action (Users, Customers, Tables, Expenses, Reservations, ExpenseCategories, DayEndHistory): not a title/description header, a swap would change layout; left alone.
- P11 Restock/Waste choice when cancelling a not-yet-started order line from Table details: `CancelOrderItemRequest.Disposition` is not set (server default: restock when not started). The order line DTO carries no "stock counted" flag, so a prompt on every cancel would be noise. Started dishes go through the amend path, which has no Disposition field.
- P11 menu grid IN STOCK tick still does not tell "switched off" from "run out".
- P7 desktop local-draft section on waiter home.
- P9 server-side hold from the cashier; combine refusing split orders (server work).
- P14 compact rail tooltips / keyboard walk; the riskiest XAML (NavItem group header, ShellView top bar, DataPage template, stacked cashier rows, PrinterSettings shared template) remains compile-checked only. No check at 960x600@200, 1024x768@125, 1366x768@125, 1920x1080@200, light and dark.
- P8 PRN-003/004/006, reprint reason on KOT, RT-008 (server/hub parameters).

## Server dependencies that may be missing

- `GET api/kitchen/orders/{ticketId}/amendments` (`IKitchenApi.GetAmendmentsAsync`, `KitchenAmendmentDto`): **no such route in `KitchenController`** (routes there: list, completed, {id}, accept/start/ready/complete/pickup/recall/handover). The Completed list falls back to the count (`AmendmentCount`) when the call 404s, but the amendment history list will be empty until the server adds the route (`KitchenAmendmentSlips` exists in Application and can feed it).
- `GET api/reports/outstanding` exists (`ReportsController`), and `DayEndSummaryDto.Adjustments` / `CashAdjustmentsTotal` are filled in `DayEndChecks`; day-end exceptions and bridge lines are derived client-side from `DayEndSummaryDto` fields already in Contracts (compiles); whether the server fills every field (no-shift payments list) was not checked.
- `MenuEntryDto.RequiresPreparation` (Quick bill, no-kitchen badge): older servers omit it, so Quick bill lists nothing.

## Rulings

- Ruling: PageHeader only on true title/description headers, not on filter toolbars — those toolbars hold search boxes and pagers in the same grid; forcing them into PageHeader would change layout with no screenshot check — cost if wrong: owner finds ~7 views whose header looks different from the rest; one XAML swap each.
- Ruling: leave the four views with their own busy/empty handling (Users, Devices, Active orders, Kitchen stock) off DataPage — two overlays would stack and the existing ones already say why the list is empty — cost if wrong: slightly different empty-state look, no behaviour loss.
- Ruling: no Restock/Waste prompt on cancelling a not-started line — the server default already restocks and the client cannot tell counted dishes from others — cost if wrong: a cashier cannot choose Waste for a dish cancelled before the kitchen started; they can use the void/refund flows which have the choice.
- Ruling: amendments call tolerates 404 — the route is missing on this server tree — cost if wrong: history list empty on a server that lacks the route, no crash.

## Tests expected to break

- `ScreenRenderingTests` (every changed XAML: Devices, Backup, Roles, Sections, Categories, Taxes, Stations, Completed orders, Day-end, Outstanding (new, must be added to the screen list), cashier workspace, Table map, KDS, order builder, theme dictionaries incl. new `Tokens.HighContrast.xaml`).
- View-model tests: `CashierWorkspaceViewModel` (new tabs/destinations, constructor if dependencies changed), `DayEndViewModel` (exceptions/adjustments/bridge lines, tolerant decimal parsing), `DayEndHistoryViewModel`, `ShiftsViewModel`, `CompletedOrdersViewModel` (new `IKitchenApi` call and constructor), `KitchenDisplayViewModel`, `OrderBuilderViewModel` (no-kitchen badge), `TableTileViewModel`, `NotificationRouter`, `BillDetailViewModel`, `ShiftCountPanelViewModel`, `DashboardViewModel`, `ThemeService`.
- Any test that mocks `IKitchenApi` with a strict fake now needs `GetAmendmentsAsync`.
- Tests that reference `ShiftBarView` or `DeviceStatusCard` (deleted).
- `PrimitivesTests` / StatusChip lookups for table tiles and the device live pill.

## Merge hot spots

- `Themes/Controls.xaml`, `Themes/DesignSystem.xaml`, `Tokens.HighContrast.xaml` (other agents touching tokens).
- `Services/Api/KitchenApi.cs` (appended method), `Services/Ui/NotificationRouter.cs`, `Services/Ui/ThemeService.cs`.
- `Modules/Billing/CashierWorkspaceViewModel*.cs` and `CashierWorkspaceView.xaml(.cs)`.
- `Modules/Cash/DayEndView.xaml` / `DayEndViewModel.cs`, `Modules/Reports/Outstanding*` (new files).
- `Modules/Kitchen/CompletedOrders*`, `KitchenDisplay*`; `Modules/Tables/TableMapView.xaml`, `TableTileViewModel.cs`.
- Any Android/web branch work has no overlap (Desktop only); `Modules/Billing/Approvals.cs` may also be touched by security work.
