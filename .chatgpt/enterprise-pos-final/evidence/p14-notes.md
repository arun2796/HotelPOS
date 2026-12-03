# Phase 14 - Windows shell + all-screen UI (UIX-001..005, 007..011) and Desktop UI gaps - evidence notes

Mode: code only (Owner directive 2026-12-03). No tests written or run, no screenshot, the app was never started. Branch `feature/p14` (worktree `HotelPOS-p14`, from 6c9472e). No EF migration. Shared docs 03/07/28/31/32/33/39 untouched.
All XAML is verified by compile only (BAML), not by loading it: a runtime XAML failure (missing resource key, bad binding path in a template) would first show in ScreenRenderingTests in Phase 19/20.

## Commits (git log feature/p14)
- f3c7487 adaptive shell + scrolling page host + grid standards + DataPage + chips (UIX-001..005, 007, 008, 009, 010, 011 partly, 012 adoption)
- 1eae7f9 waiter home: held orders, local drafts, free tables; order builder Frequent chip (Phase 7 gaps)
- 32d5a8b cashier bill: reversal rows + Reverse, line discount, bill capabilities; shift close: other-method reconciliation + warnings (Phase 9/10/12 gaps)
- 453609b cashier workspace stacked layout (pinned payment), Quick bill screen (Phase 9 gaps)
- (devices/settings/printers commit, see `git log`) Devices enrolment + Reset secret, Security.DeviceCredentialsEnforced, per-station kitchen printers, drawer pin (Phase 12/18 gaps)
- (this notes file is committed last)

## IDs now "Coded (untested)"
UIX-001, UIX-002, UIX-003, UIX-004, UIX-005, UIX-007, UIX-008, UIX-009 (scrollbar variant, see ruling 6), UIX-010 (DataPage on 20 of 30 grid views, see gaps), UIX-011 (control + `ShowTitle`; adopted by the 7 static-title headers, not yet by the 30 hand-rolled ones), BD-23 (adaptive 232/68 sidebar, remembered toggle).
Phase 7 gaps closed in code: WT2 (held orders, local drafts, free tables on the desktop waiter home), WT3 (Frequent chip, server list).
Phase 9/10 gaps closed in code: BIL-002 UI (reversal rows, Reverse), BIL-005 UI (line discount), PAY-005/SHF-008 UI (other-method reconciliation, warnings), BIL-011 layout (stacked below 1104 DIP), BIL-009/BD-18 Quick bill screen.
Phase 12 gaps closed in code: SEC-001 UI (enrolment column, Reset secret, setting), SEC-003 UI for bills (capabilities hide Pay/Finalize/Reopen/Void/Reverse/Line discount).
Phase 18 gaps closed in code: PRN-008 UI (kitchen printer per station), drawer connector pin selector.

## What was built
### (A) shell
- Window: `MinWidth 960 / MinHeight 600`. Page host `Controls/MinSizeScrollViewer`: the page fills the viewport as before; below 880 x 520 DIP it keeps that size and scrolls (the ScrollViewer sets Width/Height of the content itself, because a ScrollViewer would otherwise measure a star-sized page with infinite room). `ContentSizeFor` is a pure function (test target).
- Sidebar: `Width = SidebarWidth` (232 / 68). `ShellViewModel.IsCompactFor(width, preference)`: compact below 1280 DIP unless the user pinned it. New setting `ClientSettings.SidebarPreference` (null / "Compact" / "Expanded"); a toggle button under the brand row (AutomationId `SidebarToggle`) writes it. Compact rail: glyph centred in the 48 DIP item, tooltips (existing trigger), footer actions stacked vertically, name/role/terminal hidden (avatar tooltip carries them).
- Foldable groups (UIX-007): group header is now a keyboard-reachable button with a chevron; `NavItemViewModel.IsFolded/IsGroupCollapsed/ContainerVisible`; state per user in `ClientSettings.CollapsedNavGroups` (key = user name); default for administrators with no stored choice: Devices and System folded. The group of the open page is never folded; the rail never folds. "Kitchen stations" is now `ShowInNav: false` (still in the palette, still opens the Menu hub Stations tab), removing the duplicate.
- Status in one place (UIX-003): the top-bar chip (`controls:StatusChip`, AutomationId `ConnectionPill`) is the only live connection indicator. Sidebar `DeviceStatusCard` removed from the shell (control class kept); status bar keeps server address + failed-print and offline-printer chips; terminal name appears only in the sidebar footer; version moved to the overflow menu; the footer "notifications" button uses the `settings` icon (the bell is the notices bell only).
- Top bar (UIX-004): `Group > Title` breadcrumb + description, business-date chip (open shift's business day, else today; tooltip = wall clock), shift chip on billing terminals (state + context menu with X report / No sale / Pay in-out / Hand over / Close shift / Open shift; replaces the full-width `ShiftBarView` row in the shell, the view file is kept), search (icon below 1280 DIP), notices bell, connection chip, overflow menu (theme, notification settings, change password, shortcuts, version). Licence note + update offer + business-day notice are one dismissible strip with a count and a Details toggle; a larger count re-shows it after dismissal.
- Modals (UIX-005): shift panels and notification settings cover the whole window (sidebar, top bar, status bar), cycle Tab inside, and `HandleShortcut` ignores Ctrl+K / Ctrl+D/T/B/R / F1 while one is open (Esc still closes notification settings).
- Grids: all DataGrids (except dashboard widgets) use `HorizontalScrollBarVisibility="Auto"` instead of `Disabled` (UIX-009). Numeric columns right-aligned with `DataGrid.NumberHeader` + `Text.GridNumber` and a numeric `SortMemberPath`: Closed bills TOTAL, Expenses AMOUNT, Completed orders IN/WAIT/PREP/TOTAL (new numeric keys on `CompletedTicketRow`), Billing setup VALUE/ORDER, Sections/Tables/Categories/Modifiers/Stations/Expense categories ORDER, Modifier PRICE CHANGE, Taxes RATE %, Menu items TAX.
- `controls:DataPage` (UIX-010): one wrapper with `ItemCount`, `IsBusy`, `ErrorMessage`, `EmptyTitle/Message/Icon` = `BusyOverlay` + `EmptyState` + error banner. Applied (by script) to 20 grids in 18 views. Views that already had their own busy/empty handling (Users, Devices, Active orders, Print log, Kitchen stock, Shifts, Day-end history, Audit log) keep it.
- `PageHeader.ShowTitle` (UIX-011): the 7 headers whose title repeated the shell title (Floor plan, Cashier home, GST returns, Period close, Kitchen stock, Import, Licence) hide it and keep description + actions.
- StatusChip adoption: connection chip (shell + dashboard), chair buttons on the table page (`Status="{Binding Chair.Status}"`).

### (B) in the order given
1. Waiter home (Phase 7): Held orders list with Resume (opens the builder in EditDraft), local drafts block (reuses `DraftListViewModel`, injected as optional `ILocalDraftStore`), Free tables as buttons that open the table; builder gets a server-fed "Frequent" category chip (`GET api/waiter/frequent-items` via new `IFloorApi.GetFrequentItemsAsync`).
2. Cashier (Phase 9/10): payment lines in the bill column show reversal rows (italic, warning colour) and a Reverse link (`POST api/billing/{id}/payments/reverse`, approval `payment-reverse`, reason prompt, idempotency key); per-line "Line discount" (`PUT api/billing/{id}/items/discount`, `10%` or amount, 0 removes, reason, approval `discount`); shift close / handover list the other non-cash methods with expected value and a count box (sent as `MethodReconciliations`) and show the shift warnings; stacked layout below 1104 DIP (queue 300 | bill above a pinned payment panel that scrolls inside its own row); Quick bill button = takeaway builder limited to items with `RequiresPreparation=false`, title "Quick bill", sends and goes straight to the bill.
3. Phase 12: Devices grid gets an ENROLMENT column (HasSecret) and a "Reset secret" button (confirm, `POST api/admin/devices/{id}/reset-secret`); Settings > Security lists `Security.DeviceCredentialsEnforced`; bill capabilities (`GET api/bills/{id}/capabilities`, new `IBillingApi.GetCapabilitiesAsync`) hide Pay, Finalize, Reopen, Void, Reverse and Line discount when the server does not list the action (a `.approval` entry counts as allowed). A failed or missing answer keeps the local rule.
4. Phase 18: Printers screen: "Kitchen printers per station" cards (one `PrinterProfileEditor` per station, saved to `ClientSettings.KotPrinters`), drawer connector pin selector under the drawer checkbox, cards in a wrapping panel (no 3-column clip at 960).

### Small additive server change
`MenuEntryDto.RequiresPreparation` (default true) added to the Contracts and filled in `GetMenu` (one more selected column). Needed because the cached desktop menu had no way to know which items are counter items. No route, no migration. Older servers omit it, so Quick bill then lists nothing.

## Not reached / only partly done
- Refunds tab and Shift tab inside the cashier workspace: still the existing "Closed & refunds" and "Shift" navigation buttons (they open the Closed bills screen and Cashier home). No Refunds list in the workspace.
- Orders capabilities (`api/orders/{id}/capabilities`) were already wired by Phase 12 on the table page; nothing new done for the waiter home buttons.
- Side editor to overlay drawer below 1200 DIP (UIX-009 second half): replaced by horizontal scrolling of the grid (ruling 6). Column MinWidths not trimmed.
- DataPage not applied to: Dashboard / Table map widgets, Denominations (editable), Import wizard error grid, Gst hub, Reports (no plain grid), nor the 8 views with their own state handling; no tailored empty text per screen (generic "Nothing here yet").
- PageHeader not adopted on the ~30 hand-rolled headers (filter bars differ per screen).
- Table tiles and the table-map legend keep their solid `Brush.Status.*` fills (ruling 3); chip only on chair buttons and connection pills.
- Day-end exceptions for no-shift payments, adjustments in day-end (Phase 10 gap), outstanding report screen, day-end bridge screen (Phase 18 gaps): not built.
- Shift reconciliation panel for a manager's force close does not offer the other-method boxes.
- The compact nav rail tooltip works through the existing style trigger; no keyboard walk done.
- Unseen: nothing was rendered. Check at 960x600@200, 1024x768@125, 1366x768@125, 1920x1080@200 in light and dark.

## Rulings (Ruling: what - why - cost if wrong)
1. Ruling: the page host scrolls instead of the window growing, min content 880 x 520 DIP - at 960 x 600 the chrome (title bar 30, top bar 64, status bar 28) leaves about 892 x 478 - cost if wrong: change two numbers in `ShellView.xaml`; a page that manages its own scrolling below that may scroll twice.
2. Ruling: `SidebarPreference` is a new string setting; the old `SidebarCollapsed` bool is left unused - why: BD-23 needs three states (auto, pinned compact, pinned expanded) - cost: one dead field.
3. Ruling: table tiles keep their solid state-coloured fill; the chip is used on chair buttons and connection pills only - why: a chip inside a filled tile is the same colour twice and the tiles already show icon + label from the same tokens - cost if wrong: add `StatusChip` inside `TableTile` (4 lines per template).
4. Ruling: business-date chip shows the open shift's business day, else the calendar date; no server call - why: no existing client endpoint for "current business day" and a new route was out of scope - cost if wrong: between midnight and the business-day start without a shift it shows the next calendar day.
5. Ruling: Quick bill is a button in the cashier queue that opens the takeaway builder in a "quick" mode (no new module, no new route) - why: BD-18 says Quick Bill is the takeaway shortcut for no-prep items; a new nav module would change the per-role sidebar counts that tests pin - cost if wrong: a dedicated screen later reuses `OrderBuilderContext.QuickBill`.
6. Ruling: UIX-009 is solved with `HorizontalScrollBarVisibility="Auto"` on every grid, not with an overlay drawer - why: reachable columns at 1024 with a one-word change on 26 grids, no layout rewrite blind - cost if wrong: a grid next to a 400 DIP editor shows a horizontal scrollbar at 1024 instead of a drawer.
7. Ruling: `DataPage` binds `ErrorMessage` only in views that had no error banner of their own - why: avoid two banners - cost: none.
8. Ruling: group folding is per user name on this terminal, not on the server - why: BD-23 only specifies the sidebar toggle; a server preference needs a table - cost if wrong: folded groups do not follow a user to another terminal.
9. Ruling: reversal rows show Reverse only when the server's `PaymentDto.CanReverse` is true AND the capabilities allow `bill.reverse-payment` (or its `.approval` form) - why: both are server answers - cost if wrong: if the capabilities list never contains the reverse action for managers the link never shows (fallback is a missing/failed call only).
10. Ruling: the bill's capabilities are fetched once per bill id + row version and also hide Finalize/Pay - why: the plan wants the buttons to follow the server - cost if wrong: an extra GET per bill change; if the endpoint lists fewer actions than the local rule allowed, a button the cashier used to see disappears.
11. Ruling: stacked cashier layout below 1104 DIP page width (a 1280 DIP window with the sidebar open) and the old Medium/Compact tiers are left in code but no longer reached below 1104 - why: three panes at 1104+ fit with the Narrow tier (1072 + margins) - cost if wrong: tune `StackedBelowWidth`.
12. Ruling: station kitchen printers are edited on the Printers screen of the kitchen terminal itself (settings are per PC) - why: `KotPrinters` lives in the local settings file - cost: none.

## Tests expected to break / need updating (Phase 19)
- `NavigationGroupTests`: admin/manager navigation lists (the Stations module is hidden; "Kitchen stations" no longer a sidebar row); `IsNarrowWindow` / `SearchWidthFor` still exist and still pass (unchanged), but the narrow rule no longer drives the sidebar.
- `ShellViewModelTests`, `ShellView` render tests: sidebar width 232/68, `ApplyWindowWidth` now sets `IsSidebarCollapsed` below 1280 DIP (was always false); `ToggleSidebar` now pins a preference; the top bar no longer has the clock, theme, help buttons (overflow menu), the sidebar no longer has `DeviceStatusCard` (AutomationId `DeviceStatusCard` gone), the status bar no longer has the connection dot/text/terminal/version, the `ShiftBarView` is no longer in the shell (new AutomationIds `ShiftChip`, `BusinessDateChip`, `TopBarOverflow`, `SidebarToggle`, `BannerStrip`, `PageHost`, `TerminalName`).
- `LiveFlowScreenshots` (sets `IsSidebarCollapsed` directly, still compiles).
- `ScreenRenderingTests`: every changed XAML (shell, Cashier.xaml, CashierWorkspaceView, DashboardView, DevicesView, PrinterSettingsView, ShiftCountPanelView, TableDetailsView, 18 grid views now wrapped in `DataPage`, numeric columns).
- `CashierWorkspaceViewModelTests` / `BillingViewModelTests`: `BillLineRow` and `AmountRow` got trailing optional parameters (positional construction still compiles); `IBillingApi` has three new members (NSubstitute fakes fine, hand-written fakes must add them); `BillDetailViewModel` now calls `GetCapabilitiesAsync` on every new bill (an unmocked call returns null and is ignored).
- `PrinterSettingsViewModel` tests: constructor gained optional `IMenuApi`; `OnNavigatedToAsync` is now async.
- `DashboardViewModelTests`: constructor gained optional `ILocalDraftStore`.
- `OrderBuilderViewModelTests`: `OrderBuilderContext` gained `QuickBill`; a Frequent category chip appears when `GetFrequentItemsAsync` returns rows (a substitute returning null: none).
- `MenuTests` / Api menu JSON snapshot tests: `MenuEntryDto.RequiresPreparation`.
- `ShiftBarViewModelTests`: new `ChipText` / `BusinessDayText`.
- New tests wanted: `MinSizeScrollViewer.ContentSizeFor`, `ShellViewModel.IsCompactFor`, group folding persistence, `DataPage.IsEmptyShown`, `CompletedTicketRow` numeric keys, DataGrid convention test (money columns have `SortMemberPath` + number styles), `PageStateConventionsTests`, reversal/line-discount/reconciliation commands, capabilities gating.

## Gaps
- Nothing was run: no unit, render or screenshot test, no WPF launch. The riskiest XAML (NavItem template with the group-header button and `ItemHost`, ShellView top bar, DataPage template, CashierWorkspace stacked rows, PrinterSettings shared template) is compile-checked only.
- `ShiftBarView` file is unused by the shell now (kept for tests); `DeviceStatusCard` control unused.
- The cashier stacked mode sets row/column spans from code-behind on `SizeChanged`; if the page is first measured at a stacked width, the very first frame uses wide columns for one layout pass.
- ClosedBills `ORDER`/`TIME` MinWidth trims (UIX-009) not done.
- Reconciliation boxes accept plain decimals in the current culture only.
- Web/Android: untouched (Phase 15).

## New routes
None. No line appended to `tests/HotelPOS.Api.Tests/authorization-matrix.txt` (the only server edit adds a field to an existing response).

## Build
`dotnet build Restaurant_Pos/HotelPOS.sln` (Desktop obj/Debug deleted first): 0 errors; the Desktop project and all five test projects compile (the log was cut by the shell at the very end, so the Desktop test project was rebuilt on its own: 0 errors). Earlier builds of the shell commit alone: 0 errors.
