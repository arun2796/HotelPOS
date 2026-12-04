# pcg2-desktop notes (branch feature/c2-desktop, Windows desktop UI leftovers)

Scope: `Restaurant_Pos/src/HotelPOS.Desktop` only; no migrations; no tests written or run. Everything below is **Coded (untested)**: build checked only, no screenshot, no app run. Branched from 8b67504.

## Commits

| Commit | What |
|---|---|
| 0522fed | DataPage on Users, Devices, Active orders, Kitchen stock, Denominations, GST hub, Reports; numeric columns right-aligned with numeric sort |
| 6c1c4b6 | PageHeader on Users, Customers, Tables, Expense categories and Day-end history |
| 55523ac | Restock/Waste prompt when cancelling a not-yet-started line (Table details) |
| 32686f8 | Waiter home (Dashboard) drafts list: state, message, Retry, Check status, guarded Discard |
| (this commit) | these notes |

## Items closed (Coded, untested)

- P14 UIX-010: the seven remaining grids now use `DataPage` for loading, empty and error. The separate error banners and hand-made progress bars / empty states were removed from those views; the view models are unchanged except the helper properties below.
  - Kitchen stock: one DataPage over both the stock grid and today's movements list (`ListCount`, `EmptyTitle`, `EmptyText` on the view model, so the empty text follows the mode).
  - GST hub and Reports: `RowCount` (-1 until a table exists, so "not run yet" is not shown as empty). `ReportsViewModel.Table` now also notifies `HasNoRows` (the old notify ran before the assignment).
  - Active orders: DataPage only wraps the grid, the detail pane stays beside it.
  - Grid standards: Active orders `#` and `ITEMS` headers right-aligned, TOTAL sorts on `Order.ApproxTotal`; Kitchen stock LOW AT sorts on a new numeric `LowAt`; Denominations VALUE right-aligned and sorts on a new `ValueNumber` (typed text parsed in current then invariant culture).
- P14 UIX-011: PageHeader (description, no title, actions on the right) on the Users, Customers, Tables and Expense-categories toolbars (search, inactive checkbox, section filter, reload and the New button moved into the header's action area) and a description header on Day-end history.
- P11 STK-002: cancelling a line the kitchen has not started now asks the reason and "Return to kitchen stock" / "Waste" in one two-way prompt and sends `CancelOrderItemRequest.Disposition`. A started dish keeps the plain reason prompt (always written off, BD-21).
- P7: the waiter-home drafts list (Dashboard) already existed with Resume and Discard only. It now shows title, item count, state text, failure message and the "needs review" line, with Resume, Retry and Check status (only for a send waiting for confirmation, by-key recovery through `LocalDraftRecovery`) and Discard (hidden while waiting for confirmation), same as the Active orders drafts block.

## Not reached

- DataPage error routing on the views that already had DataPage but still show their own error banner (Customers, Tables, Expenses, Reservations, Expense categories, Audit log, Day-end history, ...): left as they are.
- PageHeader on the Expenses and Reservations filter bars (date pickers, chips, search and actions in one wrapping panel, with code-behind that collapses a label): not converted.
- Kitchen movements list has no column headers or sorting (it is an ItemsControl, not a grid).
- No check of any of this at 960x600@200, 1024x768@125, 1366x768@125 or in light and dark.
- Restock/Waste on cancelling a whole order from the desktop, and on `QtyReduce` amend (the request carries `Disposition`, no prompt added).

## Rulings

- Ruling: one two-way prompt on every not-started cancel, not only counted dishes — the order line has no "stock counted" flag and the server ignores the choice for an uncounted dish — cost if wrong: waiters see a stock question for dishes that are not counted; a flag on the line DTO would let the prompt be skipped.
- Ruling: a started dish gets no disposition prompt — the server always writes it off — cost if wrong: none for stock; a manager who wants Restock for a started dish cannot choose it.
- Ruling: error banners were removed in favour of `DataPage.ErrorMessage` on the seven grids — one look everywhere; the DataPage banner sits above the grid, not above the whole page — cost if wrong: on Active orders and Users the error moves slightly down; one XAML line to put the old banner back.
- Ruling: Expenses and Reservations toolbars stay as they are — they are wrapping filter bars with embedded actions and code-behind; forcing them into PageHeader would change their narrow-width behaviour without a screenshot to check — cost if wrong: two headers look different from the rest.
- Ruling: drafts on the waiter home reuse `DraftListViewModel` (the Active orders one) instead of a second view model — one set of retry/discard rules — cost if wrong: none; template only.

## Tests expected to break

- `ScreenRenderingTests` for every changed XAML: Users, Devices, Customers, Tables, Expense categories, Day-end history, Active orders, Kitchen stock, Denominations, GST hub, Reports, Dashboard (waiter home).
- `TableDetailsViewModel` tests that cancel a not-started line with a fake `IDialogService`: it now calls `PromptTwoWayAsync` instead of `PromptAsync`, and the request carries `Disposition`.
- `KitchenStockViewModel` / `ReportsViewModel` / `GstHubViewModel` tests that assert property-change notifications (new `ListCount`, `RowCount`, `EmptyText`).
- Any test that looks for the removed `ProgressBar` / `EmptyState` / error `Border` in these views, or for the old two-button draft row on the Dashboard.

## Merge hot spots

- `Modules/Tables/TableDetailsViewModel.cs` (`CancelItemAsync`), `Modules/Dashboard/DashboardView.xaml` (drafts block), `Modules/Reports/ReportsViewModel.cs`, `Modules/Kitchen/KitchenStockViewModel.cs`, `Modules/Gst/GstHubViewModel.cs`, `Modules/Cash/DenominationsViewModel.cs`.
- Views with a new header or DataPage: `Modules/Admin/{Users,Devices,Tables}View.xaml`, `Modules/Customers/CustomersView.xaml`, `Modules/Expenses/ExpenseCategoriesView.xaml`, `Modules/Cash/{DayEndHistory,Denominations}View.xaml`, `Modules/Orders/ActiveOrdersView.xaml`, `Modules/Kitchen/KitchenStockView.xaml`, `Modules/Gst/GstHubView.xaml`, `Modules/Reports/ReportsView.xaml`.
- No overlap with Android or Client.Shared (not touched).
