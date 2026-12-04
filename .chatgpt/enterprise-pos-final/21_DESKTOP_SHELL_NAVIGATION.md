# 21 Desktop shell and navigation (WPF) — source audit

Branch `feature/enterprise-restaurant-pos-final` @ `6e770eb`. Read-only source review: nothing built, run or screenshotted. Effective sizes are DIP (= physical px ÷ scale). Prior claims (docs 07/08/09/18) were re-checked against source, not trusted.

## 1. Shell anatomy as built
| Region | Source | As built |
|---|---|---|
| Window | `Shell/MainWindow.xaml:12-13` | 1366×800 start, **MinWidth 1024 / MinHeight 680 DIP**; F11 kiosk toggle (`MainWindow.xaml.cs:17-40`) |
| Sidebar | `Shell/ShellView.xaml:27` | **fixed `Width="196"`**, navy `Brush.Sidebar #142235`; brand row 44 (`:35`); `ListBox` nav, scrollbar 6 px (`:50-84`); footer = `DeviceStatusCard` + avatar/name/roles + 3 icon buttons (`:88-130`) |
| Nav item | `Themes/DesignSystem.xaml:1354-1430` | height `Size.NavItem` 38 (compact) / 46 (comfort) (`Density.*.xaml:23`); 26 px glyph column; selected = filled emerald pill (`:1402-1407`); collapsed-rail triggers exist (`:1409-1417`, tooltip `:1426-1428`) but are unreachable (UIX-002) |
| Top bar | `ShellView.xaml:180-233` | 64 px: title + description, SearchBox 240/140 (`ShellViewModel.cs:280-285`), clock (`DateTime.Now`, `ShellViewModel.cs:560`), theme, notices bell, help, connection `StatusBadge` |
| Row under top bar | `ShellView.xaml:143-176` | `ShiftBarView` (billing terminals) + licence banner + update banner, all `Auto` height |
| Content | `ShellView.xaml:234` | `TransitioningContentControl` (respects `SystemParameters.ClientAreaAnimation`, `Controls/TransitioningContentControl.cs:22`) |
| Status bar | `ShellView.xaml:250-300` | 28 px row spanning both columns (does not overlay content): status dot + text, server + terminal, failed-print chip, version |
| Overlays | `ShellView.xaml:237-246, 303-404, 407-468`; `MainWindow.xaml:25-60` | shift panels and notification prefs (content column only), notices card 380, Ctrl+K palette 640, dialogs 480 |

## 2. Screen inventory (every WPF view)
Roles = `ModuleRegistry.All` audience (`Services/Navigation/ModuleRegistry.cs:78-167`); Perm = `ModulePermissions` (`:172-204`). Sidebar filter `ForUser` (`:209-215`): Admin role sees every permission-gated module; modules without a Perm are role-gated. A=Admin M=Manager C=Cashier W=Waiter K=Kitchen.

| Group | Nav entry (key) | View / VM | Roles | Perm |
|---|---|---|---|---|
| Overview | Dashboard (`dashboard`) | `Dashboard/DashboardView` | A M W | role |
| Overview | Cashier home | `Cash/CashierHomeView` | C | role |
| Service | Tables | `Tables/TableMapView` (+ embedded `TableDetailsView`) | A M W C | tables.operate |
| Service | Takeaway | `Orders/OrderBuilderView` (DefaultParameter Takeaway) | A M W C | orders.create |
| Service | Reservations | `Reservations/ReservationsView` | A M W C | reservations.view |
| Service | My Orders | `Orders/OrderListView` (`MyOrdersViewModel`) | A M W C | orders.create |
| Service | Orders | `Orders/ActiveOrdersView` (template in `Themes/Admin.xaml:8`) | A M | role |
| Service | Kitchen Display | `Kitchen/KitchenDisplayView` (read-only when no kitchen.operate, `KitchenDisplayViewModel.cs:344-349`) | A M K | kitchen.view |
| Service | Completed Orders | `Kitchen/CompletedOrdersView` | A M K | kitchen.view |
| Service | Kitchen stock | `Kitchen/KitchenStockView` | A M K | menu.availability |
| Service | Billing | `Billing/CashierWorkspaceView` (hosts `BillingQueueView` + `BillDetailView`; template `Themes/Cashier.xaml:10`) | A M C | billing.operate |
| Service | Closed Bills | `Billing/ClosedBillsView` | A M C | billing.operate |
| Cash & Day End | Cash shifts / Day End / Day End History / Expenses | `Cash/ShiftsView`, `Cash/DayEndView`, `Cash/DayEndHistoryView`, `Expenses/ExpensesView` | A M | shift.manage / dayend.run / dayend.run / expenses.view |
| Reports & Tax | Reports / Tax Returns / Period Close | `Reports/ReportsView`, `Gst/GstHubView`, `Gst/PeriodCloseView` | A M / A M / A | reports.view / gst.view / period.close |
| Set-up | Menu | `MenuAdmin/MenuAdminView` (tabs: Categories, MenuItems, Modifiers, Taxes, Stations, MenuPreview page views) | A M | menu.manage |
| Set-up | Sections & Tables | `Admin/FloorView` (embeds `SectionsView`, `TablesView`) | A M | tables.manage |
| Set-up | Floor plan | `Admin/FloorEditorView` | A | floor.layout.manage |
| Set-up | Payments & discounts | `Billing/BillingSetupView` | A M | role |
| Set-up | Customers (hidden, `ShowInNav:false`, palette only) | `Customers/CustomersView` | A M C | billing.operate |
| Set-up | Import | `Licensing/ImportWizardView` | A M | import.run |
| People | Users / Roles & Permissions | `Admin/UsersView`, `Admin/RolesView` | A | users.manage / roles.manage |
| Devices | Devices / Printers / Kitchen stations / This Terminal / Print Log | `Admin/DevicesView`, `Printing/PrinterSettingsView`, `MenuAdminView` (Stations tab), `Config/ConfigurationView`, `Printing/PrintLogView` | A / A M / A / A M / A M C | devices.manage / role / role / role / billing.operate |
| System | Restaurant Settings | `Admin/SettingsHubView` (embeds `SettingsView`, `TemplateStudioView`, `ExpenseCategoriesView`) | A | settings.manage |
| System | Backup / Server / Licence / Audit Log | `Admin/BackupView`, `Admin/ServerView`, `Licensing/LicenseView`, `Admin/AuditLogsView` | A / A / A / A M | backup / server / license / audit |
| — (no nav) | Login, ChangePassword, UpdateRequired, first-run Configuration | `Auth/*View`, `Config/ConfigurationView` | all | — |
| — (no nav) | Panels/dialogs | `Cash/ShiftBarView`, `ShiftCountPanelView`, `CashMovementPanelView`, `ShiftReportPanelView`, `DenominationSheetView`, `DenominationsView`, `Printing/PrintPreviewView`, `Shell/NotificationPreferencesView`, `Common/NotificationPreferencesSection`, `Common/PlaceholderView` | per host | — |

Sidebar length per role (count of `ShowInNav` modules): **Admin 35 items in 8 groups**, Manager 27, Cashier 9, Waiter 5, Kitchen 3.

Owner-spec gaps (no screen found in source): Admin — restore UI not verified (Backup view), "updates" only as a banner; Manager — table groups, waiter assignment (only per-order transfer, `OrdersController.cs:89`), exceptions view, approval queue (approvals are inline password dialogs, `MainWindow.xaml:34-39`). Manager holds `kitchen.operate` (`RolePermissionMap.cs:16`) so the "kitchen monitor" is a full board, not a monitor.

## 3. Issues

### UIX-001 — Window minimum exceeds the effective screen at common scale factors · P1
- Evidence: `Shell/MainWindow.xaml:13` `MinWidth="1024" MinHeight="680"` (DIP).
- Reproduction: 1366×768 @125 % → 1093×614 DIP minus taskbar ≈ 1093×574; 1920×1080 @200 % → 960×540; 1024×768 @125 % → 819×614. WPF enforces Min* over the maximized size, so the window extends past the work area: the 28 px status bar and the bottom of every page (payment CONFIRM column, dialog buttons) fall under the taskbar/off-screen.
- Root cause: minimum sized in DIP for the 100 % case only.
- Fix: `MinWidth="800" MinHeight="540"`; in `ShellView.OnWindowSizeChanged` force the compact rail below 1100 DIP (UIX-002) and wrap `ShellView.xaml:234` content row in a vertical `ScrollViewer` only when `ActualHeight < 600`; keep the cashier `Compact` tier (`CashierWorkspaceView.xaml.cs:19-20`, needs 768+32 DIP).
- Verification: new `ShellLayoutTests.ShellFitsWorkArea` rendering `ShellView` at 1093×574, 960×540, 819×574 and asserting status bar `ActualHeight>0` inside bounds and no element `ActualWidth` > host; manual 1366×768 @125 % eye-check of Billing.

### UIX-002 — Sidebar never collapses; collapse code is dead and comments are stale · P2
- Evidence: `ShellView.xaml:26-27` fixed 196; `ShellViewModel.cs:80` forces `_isSidebarCollapsed=false`; `ApplyWindowWidth` sets `IsSidebarCollapsed=false` and stores `_narrowWindow` that is never read (`:305-315`); `ToggleSidebar` resets to false (`:327-336`); `AutoCollapseBelowWidth=1440` unused (`:273-275`); `ShellView.xaml.cs:46-48` and `CashierWorkspaceView.xaml:13-14` still claim auto-collapse; NavItem collapsed triggers unreachable (`DesignSystem.xaml:1409-1428`).
- Reproduction: resize to 1024 wide → sidebar stays 196 DIP, content 812 DIP; no toggle in UI.
- Root cause: "Option B" fixed width chosen by owner; Phase 21 adaptive code left half-removed.
- Fix: per new spec — bind `Sidebar.Width` to `SidebarWidth` (232 expanded / 68 compact); `ApplyWindowWidth`: compact when width < 1280 DIP unless the user pinned expanded (`ClientSettings.SidebarCollapsed`, already persisted at `:330-335`); restore a toggle button in the brand row; set `DeviceStatusCard.IsCompact` from the same flag (`ShellView.xaml:90`, control supports it, `Controls/DeviceStatusCard.cs:23`); hide footer name/roles and stack the 3 footer buttons vertically when compact; delete stale comments.
- Verification: `ShellViewModelTests.ApplyWindowWidth_CollapsesBelow1280_UnlessPinned`; render test at 1024 and 1920 asserting sidebar 68/232 and every `NavItem` has a ToolTip when collapsed.

### UIX-003 — Connection, terminal and version shown 2–3 times; two identical bell icons · P2
- Evidence: connection — sidebar `DeviceStatusCard` (`ShellView.xaml:89-91`), top-bar `StatusBadge` (`:230`), status-bar dot+text (`:259-278`); terminal name — `:89` and `:284`; version — `:90` and `:297`. Bell glyph twice: footer "Notifications…" preferences (`:113-117`) and top-bar notices (`:216-226`).
- Reproduction: any signed-in screen; disconnect the server → three indicators change at once.
- Root cause: status bar kept after Phase 21 added the card and the pill.
- Fix: keep the top-bar pill as the single live indicator; status bar keeps server address + failed-print chip only; sidebar card shows terminal name only (no state) or is removed; footer preferences button uses `settings`/`sliders` icon.
- Verification: XAML assertion test `ShellView_HasSingleConnectionIndicator` (count elements bound to `StatusBar.ConnectionDisplay`/`Status` == 1); visual check.

### UIX-004 — Top bar lacks breadcrumb, business date, shift status and quick actions; stacked banners eat height · P2
- Evidence: top bar content `ShellView.xaml:189-231` (title/description, search, clock, 3 icons, pill); clock is wall time `ShellViewModel.cs:560`, not the business day; shift state is a separate full-width row (`:143-145`) only on billing terminals; licence + update banners stack in the same `Auto` row (`:148-175`).
- Reproduction: cashier at 1366×768 with licence warning + update + shift bar → three extra rows above the page; no business date anywhere in the shell after midnight.
- Root cause: top bar designed for title + search only.
- Fix: top bar = `Group › Title` breadcrumb (from `NavItemViewModel.Group`), business-date chip (server day state), shift chip (reuse `ShiftBarViewModel` summary; click opens panel), pill, notices; search collapses to icon < 1280 (existing `TopBarSearchWidthCompact` path); banners merge into one dismissible strip with a count.
- Verification: `ShellLayoutTests.TopBar_NoClipAt1024` (all right-side elements `ActualWidth>0`, title `ActualWidth ≥ 160`); unit test business-date chip after 00:00 shows previous business day while day open.

### UIX-005 — Shell overlays are not modal to the whole window · P3
- Evidence: shift-panel and preferences overlays span only `Grid.Row="1" Grid.RowSpan="2"` of the content column (`ShellView.xaml:237, 243`); sidebar, top bar and Ctrl+K stay live (`ShellViewModel.cs:397-447`).
- Reproduction: open a shift count panel, click another sidebar item → page changes underneath while the panel stays open.
- Fix: move both overlays to `Grid.RowSpan="2" Grid.ColumnSpan="2"` at shell root (like the palette, `:407`), trap focus, ignore nav shortcuts while open.
- Verification: `ShellViewModelTests.HandleShortcut_IgnoredWhilePanelOpen`.

### UIX-006 — Nav item states: no keyboard-focus state, fill-only active indicator, focus ring overlaps neighbours · P3
- Evidence: `DesignSystem.xaml:1355` uses global `Focus.Visual` (`Margin="-3"`, `:53-61`) while items are 1 DIP apart (`Grid Margin="10,1"`, `:1371`); triggers only `IsMouseOver` and `IsSelected` (`:1399-1407`); selection = emerald fill `Brush.SidebarSelected` (`Tokens.Light.xaml:86`).
- Fix: add 3 DIP left accent bar on selected (as `Cat.Item`, `:1434-1460`), `IsKeyboardFocusWithin` trigger with an inset 2 DIP `Brush.Focus` border inside `Root`, item gap 2 DIP.
- Verification: keyboard-only walk of the sidebar in both themes; contrast check of focus border ≥ 3:1 on `#142235`.

### UIX-007 — Admin navigation is a flat 35-item list with no hierarchy; footer consumes ~200 DIP · P2
- Evidence: `ModuleRegistry.cs:78-167` (flat records, no parent); footer `ShellView.xaml:88-130` (card + 38 avatar + 36 button row + paddings).
- Reproduction: Admin at 1024×680 → nav viewport ≈ 680−~30 (title bar)−28−68−~200 ≈ 350 DIP ≈ 8 visible items out of 35 + 7 group headers.
- Root cause: one level of grouping, every hub listed separately (e.g. Kitchen stations duplicates the Menu Stations tab, `:150-151`).
- Fix: collapsible groups (header click toggles, state persisted per user), remove `Stations` duplicate, move Server/Licence/Backup under "System" collapsed by default, compact footer (UIX-002).
- Verification: render test asserting all groups reachable by keyboard; count of top-level visible rows for Admin ≤ 16 when System/Devices collapsed.

### UIX-008 — Money/time columns left-aligned and sorted as strings · P2
- Evidence: `Billing/ClosedBillsView.xaml:56` TOTAL bound to `TotalText` (string, `ClosedBillsViewModel.cs:24`); `Expenses/ExpensesView.xaml:107` AMOUNT bound to `"₹ " + Money.Format(...)` (`ExpensesViewModel.cs:64`); `Kitchen/CompletedOrdersView.xaml:41-44` IN/WAIT/PREP/TOTAL; no `Text.GridNumber`/`DataGrid.NumberHeader` (styles exist, `DesignSystem.xaml:1042-1049`). Grid sorting is enabled by default.
- Reproduction: Closed Bills → click TOTAL → ₹1,200.00 sorts before ₹200.00; amounts ragged-left.
- Fix: `SortMemberPath="Bill.GrandTotal"` / `Amount`, `HeaderStyle={StaticResource DataGrid.NumberHeader}`, `ElementStyle={StaticResource Text.GridNumber}` on every money/count/duration column; audit all 30 grid views (survey §4).
- Verification: `DataGridConventionsTests` — reflection over XAML: any column whose binding ends in `Text` and header in {TOTAL, AMOUNT, QTY, PAID, DUE, WAIT, PREP} must have `SortMemberPath` and the number styles.

### UIX-009 — Grids with horizontal scroll disabled clip columns at 1024 · P2
- Evidence: `ClosedBillsView.xaml:15` fixed 400 DIP side column, `:50` `HorizontalScrollBarVisibility="Disabled"`, column MinWidth sum 637 (`:52-57`); `ExpensesView.xaml:100` disabled, MinWidth sum 760 (`:105-111`) beside a 400 DIP editor (`:152`).
- Reproduction: window 1024 → content ≈ 812 − 48 margin − 400 = 364 DIP for a 637 DIP grid → TOTAL and STATUS invisible and unreachable; Expenses with the editor open → 344 DIP for 760.
- Fix: below 1200 DIP the detail/editor column becomes an overlay drawer (`controls:AdaptivePanel` exists in `Controls/AdaptivePanel.cs`); otherwise `HorizontalScrollBarVisibility="Auto"`; trim MinWidths of low-value columns (ORDER, TIME).
- Verification: render test at 1024×680 asserting the last column's right edge ≤ grid viewport width or a visible horizontal scrollbar.

### UIX-010 — Loading/empty/error states inconsistent across grid pages · P3
- Evidence (survey of 30 grid views, §4): no loading indicator — ClosedBills, BillingSetup, Denominations, PeriodClose, CompletedOrders, ImportWizard, DayEndHistory, Shifts, KitchenStock, ActiveOrders, PrintLog; no empty state — AuditLogs, Backup, Sections, Tables, BillingSetup, ClosedBills, Customers, Expenses, ExpenseCategories, Menu pages (Categories/Items/Modifiers/Stations/Taxes), Reservations, CompletedOrders, PeriodClose.
- Fix: one `controls:BusyOverlay` + `controls:EmptyState` + `Banner.Error` wrapper template (`DataPage` style) applied to every list page; VM base exposes `IsBusy/IsEmpty/ErrorMessage` (most already do).
- Verification: `PageStateConventionsTests` — every View containing a DataGrid references `BusyOverlay` and `EmptyState`.

### UIX-011 — Page headers hand-rolled on 30 of 40 pages · P3
- Evidence: `controls:PageHeader` used in 10 views only (FloorEditor, CashierHome, DayEnd, Shifts, GstHub, PeriodClose, KitchenStock, ImportWizard, License, Reports). UNCONFIRMED: whether those headers repeat the top-bar title (`ShellView.xaml:190`).
- Fix: shell owns title/breadcrumb; pages use `PageHeader` for toolbar/actions only (title hidden), uniform 24/16 spacing.
- Verification: XAML convention test: top-level module views start with `PageHeader`.

### UIX-012 — Status tokens incomplete and two pairs indistinguishable · P3
- Evidence: `Themes/Tokens.Light.xaml:93-99` (mirrored `wwwroot/css/tokens.css:60-66`): Available = Ready `#15803D`, Occupied = Ordering `#2563EB`; no tokens for Reserved, Cleaning, Payment pending, Partially paid, Completed, Offline, Error (ChairStatus has Reserved/Cleaning, PaymentStatus has PartiallyPaid — `Contracts/Enums/*.cs`).
- Fix: add `Brush.Status.{Reserved,Cleaning,PaymentPending,PartiallyPaid,Completed,Offline,Error}` + soft variants to both token files and `StatusPresentation` (single map in Contracts); keep icon+label so meaning is never colour-only.
- Verification: extend `WebTokenContractTests` to assert the new keys exist in both XAML and CSS and pairwise ΔE ≥ 10 for distinct states.

## 4. Grid survey (counts of state markers per view)
Loading = `IsLoading|IsBusy|BusyOverlay`; Empty = `IsEmpty|HasNo|EmptyState`; NumStyle = `Text.GridNumber|NumberHeader`. Zero NumStyle with money columns: ClosedBills, Expenses, BillingSetup, Customers, CompletedOrders. Virtualization: `EnableRowVirtualization=True` globally (`DesignSystem.xaml:973`), no view disables it.

## 5. Proposed design (minimal, reuses existing tokens/controls)
1. **Adaptive rail**: `ShellViewModel.SidebarWidth` = 232 / 68; compact automatically < 1280 DIP, user toggle persisted in `ClientSettings.SidebarCollapsed`; reuse NavItem collapsed triggers + tooltips (`DesignSystem.xaml:1409-1428`) and `DeviceStatusCard.IsCompact`. Groups collapsible; selected item = emerald fill + 3 DIP white left bar; keyboard focus = inset `Brush.Focus` border.
2. **Footer**: avatar (initials, tooltip = name · roles), one "account" menu button (password, notifications, sign out). Name/role lines `TextTrimming` + tooltip (already) only when expanded.
3. **Top bar (64)**: `[Group › Title]` · flexible gap · business-date chip · shift chip (cashier/manager) · search (240 → icon < 1280) · notices bell · connection pill. Clock moves into the business-date chip tooltip.
4. **Status bar (28)**: server address + failed prints only; no connection state.
5. **Content**: `PageHeader` (actions only), max form width 720 DIP for settings/forms, list pages use one `DataPage` template (busy/empty/error), side editors become drawers < 1200 DIP.
6. **Min size**: 800×540 DIP supported (rail compact, cashier compact tier), 1024×600+ full.
7. **Tokens**: add missing status brushes (UIX-012); spacing stays 4/8/12/16/24 (`--sp-*` / existing Thickness keys).
