# 06 Module and Screen Inventory (Windows + Android, by role)

Reconciled 2026-12-04 against `Restaurant_Pos/src/HotelPOS.Desktop/Services/Navigation/ModuleRegistry.cs`, `HotelPOS.Client.Shared` (`@page` routes) and the tests.
Role names are the defaults of 05 (Admin, Manager, Cashier, Waiter, Kitchen); a module is shown by permission, the role column is the default grant. "Test" = the strongest automated
evidence for the screen (all automated tests are view-model / bUnit / WPF-render level). "Eye-check" = a screenshot someone looked at. No row below was verified on a real device,
printer or by a restaurant user; see 34, 15 and 35.

## A. Windows desktop (WPF, one shell, 8 navigation groups)

Shell: adaptive sidebar (232 DIP, 68 DIP rail below the auto-collapse width, BD-23), top bar (search, connection, notifications), status bar. Test: `ShellTests`,
`NavigationGroupTests`, `ScreenRenderingTests` (92 screens render without binding errors; 13 size/DPI cells), `LayoutAuditTests`. Eye-check: 35 screenshots, about 18 looked at (`evidence/screens-p20/`, p20-visual-notes).

| Group | Module (screen) | Default roles | Test | Eye-check |
|---|---|---|---|---|
| Overview | Dashboard | Admin, Manager, Waiter | `DashboardViewModelTests`, `DashboardPanelTests`, `WaiterHomeTests` (waiter home: groups, kitchen, ready, held, free tables, pickup) | p20 x3 + waiter dark |
| Overview | Cashier home | Cashier | `CashierHomeViewModelTests` | - |
| Service | Tables (floor map, table details, chair chips, seat/join/move/combine) | Admin, Manager, Waiter, Cashier | `TableMapViewModelTests`, `ChairGroupsTests`, `CombineOrdersTests`, `JoinedTableChairsTests`, `TableOverviewAndMyTablesTests` | p20 table map x2 |
| Service | Order builder (dine-in, takeaway, delivery, append, held, quick bill) | Admin, Manager, Waiter, Cashier | `OrderBuilderTests`, `OrderBuilderChairTests`, `AppendRulesTests`, `HeldOrderTests`, `QuickBillTests`, `FrequentChipTests`, `CancelItemDispositionTests` | not captured |
| Service | Takeaway | Admin, Manager, Waiter, Cashier | `OrderBuilderTests` | - |
| Service | Reservations (and waiting list) | Admin, Manager, Waiter, Cashier | Application `ReservationTests`, `ReservationIntegrityTests`; Desktop render only. Promote button: Desktop `WaitlistPromotionViewModelTests` (8), Android/web table page Client `WaiterScreensTests.Waitlist` (4); no waiting-list list/add screen | - |
| Service | My Orders | Admin, Manager, Waiter, Cashier | `WaiterHomeTests` (pickup history) | - |
| Service | Orders (active orders, management) | Admin, Manager | render only | dashboard grid fixed in p20 |
| Service | Kitchen Display | Admin (read-only), Manager, Kitchen | `KitchenDisplayViewModelTests`, `AdminMonitoringAndPickupTests` | p20 kitchen 1366 |
| Service | Completed Orders | Admin, Manager, Kitchen | `CompletedOrdersTests` (10) | - |
| Service | Kitchen stock | Admin, Manager, Kitchen | render only | - |
| Service | Billing = Cashier workspace (queue, active, held, hand over, refunds, shift tabs; bill pane; payment pane) | Admin, Manager, Cashier | `BillingViewModelTests`, `CashierWorkspaceTabsTests`, `CashierMoneyActionsTests`, `CashierWorkspaceLayoutTests` | p20 x8 (1366 wide, 1024/1093/960 stacked, light + dark) |
| Service | Closed Bills | Admin, Manager, Cashier | render only | - |
| Cash & Day End | Cash shifts (open, X/Z, handover, close, force close) | Admin, Manager | `CashViewModelTests`, `ShiftReconciliationViewModelTests` | p20 shifts |
| Cash & Day End | Day End (checks, summary, exceptions, adjustments, outstanding) | Admin, Manager | `DayEndSummaryAndOutstandingTests` (15) | p20 day-end checks |
| Cash & Day End | Day End History, Expenses | Admin, Manager | `ExpensesViewModelTests`; history render only | - |
| Reports & Tax | Reports (daily, hourly, items, payments, cancellations, ...) , Outstanding | Admin, Manager | `ReportViewModelTests`, Outstanding in `DayEndSummaryAndOutstandingTests` | p20 reports dark |
| Reports & Tax | Tax Returns (GST hub), Period Close | Admin, Manager / Admin only | `GstViewModelTests` | - |
| Set-up | Menu (dishes, categories, modifiers, taxes, stations, portions), Sections and Tables, Floor plan, Payments and discounts, Customers, Import | Admin, Manager (Floor plan Admin; Customers also Cashier) | `MenuItemPortionEditorTests`, `FloorEditorViewModelTests`, `CustomersViewModelTests`; import render only | p20 menu 960 dark, import |
| People | Users, Roles and Permissions | Admin | `SecurityViewModelTests`, `RolesPermissionCatalogueTests` | p20 users x3 |
| Devices | Devices (enrolment, reset secret), Printers, Kitchen stations, This Terminal, Print Log | Admin / Admin, Manager / Admin / Admin, Manager / Admin, Manager, Cashier | `DeviceEnrolmentTests`, `PrinterSettingsViewModelTests`, `PrintLogViewModelTests`, `PrintQueueTests` | p20 devices x2, printers x3 |
| System | Restaurant Settings, Backup, Server, Licence, Audit Log | Admin (Audit also Manager) | `OperationsViewModelTests`, `LicensingViewModelTests` | - |
| Entry | First-run server setup, Login, Change password | all | `AuthTests`, `ConfigurationTests` | p20 login |

## B. Android (MAUI Blazor Hybrid, shared Razor client)

Shell: phone bottom bar (below 600 px), nav rail (600-1023 px), two-pane order builder from 1024 px; shell mode follows the route (waiter, kitchen, menu setup). Test: Client `ShellModeAndBackTests`
(31), `ShellTests`, `WaiterScreensTests` (+ChairGroups, JoinedTables, AndroidWave, WindowedMenu), `KitchenBoardTests`, `StatusChipTests`. bUnit has no viewport or WebView.
Emulator spot-check (API 34, not a test): phone 393x852 and tablets 600x960, 800x1280, 1280x800 for sign-in, tables, builder, review, send, kitchen accept (p21-android, `evidence/screens-android-p21/`).

| Route | Screen | Roles | Test |
|---|---|---|---|
| `/server` | Server address + Test connection | all (first run) | `ServerAddressTests`; emulator spot-check |
| `/signin`, `/change-password`, `/settings` | Sign in, change password, settings | all | `ChangePasswordPageTests`, `SessionTransportTests` |
| `/` `/home` | Home (waiter: my groups, ready food, held, pickup; manager: overview) | Waiter, Manager | `WaiterHomePageTests`, `WaiterMyTablesTests` |
| `/tables`, `/tables/{id}` | Floor map, table details (groups, chairs, actions by server capabilities, bill request, withdraw, supplemental, combine, Mark departed, Release chair) | Waiter, Manager | `TablesFloorMapTests`, `WaiterScreensTests*` |
| `/tables/{id}/order[/{orderId}/add]`, `/orders/new`, `/orders/{id}[/add]` | Order builder (menu windowed, chair picker across joined tables, held/draft resume, review and send, Add More Items) | Waiter, Manager | `OrderComposerTests`, `WaiterOrderWorkspaceScreensTests`, `WaiterDraftIdentityScreensTests`, `WaiterHeldOrderScreensTests`, `WaiterPendingDraftScreensTests` |
| `/my-orders` | My orders | Waiter | `WaiterScreensTests` |
| `/kitchen`, `/kitchen/completed`, `/kitchen/station`, `/kitchen/stock` | Kitchen board (New/Preparing/Ready), recall approval, completed, station tab, stock and sold-out | Kitchen, Manager (view) | `KitchenBoardTests`, `KitchenRecallApprovalTests`, `KitchenUncollectedAndMotionTests`, `KitchenRulesTests` |
| `/menu-admin` | Menu setup tabs: Dishes, Options, Taxes, Stations, Import | by permission (menu.manage, billing.setup.manage, menu.stations.manage, import.run) | `MenuAdminTabsTests` (11) |
| Sheets | Manager approval, combine orders, table picker, item options, bottom sheet | as parent | `KitchenRecallApprovalTests`, `WaiterScreensTests.AndroidWave` |

Not on Android by decision BD-17: payment collection, refunds, cash shift, day end, reports, printing to thermal devices. Admin kitchen monitoring is read-only on both clients.

## C. Gaps in this inventory
- No screen was operated by a restaurant user (UAT, 35). No real-phone or physical-tablet run exists.
- Wave 2 (merged) added the "Seat next waiting party" button (Desktop reservations screen: table picker; Android/web table details page: only with a free chair) and keeps paid orders on the waiter "My tables" cards (`fpg-wave2-notes.md`). No waiting-list list or add screen exists on either client, and the new buttons were not eye-checked in WPF or on an emulator.
- Windows UI verification (render harness, `fpg-uiwin-notes.md`) and Android emulator verification (`fpg-uiandroid-notes.md`) are done and summarised in 15 and 34; open Windows items D6-D10 and the Android items "phone landscape scrolls" and "Send behind the keyboard" are listed there. Physical devices remain PENDING.
