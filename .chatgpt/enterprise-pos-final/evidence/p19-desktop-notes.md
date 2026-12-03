# Phase 19, Test Wave B: HotelPOS.Desktop.Tests (worktree HotelPOS-t-desktop, branch feature/t-desktop, base 9940fec)

Logs in this folder: `p19-desktop-run1.log` (first full run), `p19-desktop-run2-filtered.log` (filtered re-run of the failing classes),
`p19-desktop-run2.log` (second full run, one failure: a hard-coded screen count), `p19-desktop-final.log` (third and last full run).
Build: `rm -rf src/HotelPOS.Desktop/obj/Debug` then `dotnet build tests/HotelPOS.Desktop.Tests` (0 errors, 0 warnings), then `dotnet test --no-build`.
No hang happened (the old "init" hang of ScreenRenderingTests did not recur in any of the three full runs, ~3 min each).

## Counts
| | Total | Passed | Failed | Skipped | Time |
|---|---|---|---|---|---|
| Before (run 1, untouched code) | 619 | 593 | 24 | 2 | 2 m 53 s |
| After (final run) | 711 | 709 | 0 | 2 | 2 m 57 s |

92 tests added (711 - 619). The 2 skipped are the same two as always (`HOTELPOS_E2E` end-to-end, `HOTELPOS_LIVE_SCREENS` live screenshots), opt-in by environment variable.
Nothing skipped, no assertion deleted, no test removed. Full runs used: 3.

## Failures of run 1 grouped by root cause
(a) = test encoded old behaviour a later phase changed on purpose; (b) = real bug in the new Desktop code; (c) unclear.

| # | Root cause | Tests | Kind | Fix |
|---|---|---|---|---|
| 1 | Phase 13 reduced-motion `MultiDataTrigger` in the `ProgressBar` template used `RelativeSource TemplatedParent`; inside a template trigger that resolved to the hosting `ContentPresenter`, so every indeterminate bar logged `'IsIndeterminate' property not found on 'object' 'ContentPresenter'` | `ScreenRenderingTests.AllScreens_RenderWithoutXamlOrBindingErrors` and 13 `KeyScreens_RenderAtSupportedResolutionsAndDpi_WithoutBindingErrors` rows (every resolution/DPI row that ran) | **(b)** | `Themes/DesignSystem.xaml`: both conditions bind `IsIndeterminate` with `RelativeSource Self` (production fix 1) |
| 2 | Phase 8 PRN-002: the KOT auto-printer calls `PrintAsync(type, id, quietWhenUnconfigured: true, autoPrint: true)` | `PrintQueueTests.KotAutoPrint_FiresOnlyForTheDevicesStation...` (2 rows) | (a) | stub and assertion take `autoPrint: true` |
| 3 | Phase 8: `PrintQueue.Changed` also fires when a job succeeds (print log shows outcome inline), so 2 not 1 | `PrintQueueTests.AFailingPrinter_IsRetried...` | (a) | expects 2, waits for it (race-free) |
| 4 | Phase 14 UIX-007: "Kitchen stations" is `ShowInNav: false` (palette only, no duplicate sidebar row) | `NavigationGroupTests` x2 (Devices group keys; "every module in nav except Customers") | (a) | Stations removed from the expected Devices keys and added to the exception, with comments |
| 5 | Phase 17 RT-003: table-map reloads on events go through the 250 ms coalescing `RefreshCoordinator` | `TableMapViewModelTests.AnEventForAnUnknownTable_ReloadsTheMap`, `FloorEditorViewModelTests.TableMap_FallsBack...` | (a) | wait (poll up to 2 s) for the coalesced GetMap call, same count assertions |
| 6 | Cashier workspace now has Active / Held / Hand over / Refunds (and Shift) chips after the five queue chips | `CashierWorkspaceViewModelTests.Chips_FilterTheQueue_AndCountTheBills` | (a) | first five chip counts asserted as before (`Take(5)`) |
| 7 | Phase 17 RC2: opening a draft with an unconfirmed key calls `GetByKeyAsync`; the NSubstitute default for that class result is null | `OrderBuilderViewModelTests.AnUnconfirmedSend_IsNeverTreatedAsStale`, `ARestoredUnconfirmedSend_Replays...` (NullReference in `AutoCheckPendingKeyAsync`) | (a), fixture only | default stub in the test class constructor: NOT_FOUND (tests that care override it). Production code reads a server answer, never null, so no production change |

(8) `ScreenRenderingTests.AllScreens...` also pins `rendered.Should().HaveCount(88)`; after the four new screens below it is 92 (run 2 failed only on that count, binding errors were empty).

## PRODUCTION code changed (2 fixes, 2 files)
1. `Restaurant_Pos/src/HotelPOS.Desktop/Themes/DesignSystem.xaml` (ProgressBar template, two `MultiDataTrigger` conditions): `RelativeSource TemplatedParent` -> `RelativeSource Self`.
   Why: the trigger lives on the ProgressBar itself; with `TemplatedParent` WPF looked at the parent that hosts the bar (a `ContentPresenter` in DataPage/BusyOverlay/hosted views) and reported a binding error for every indeterminate bar on nearly every screen, which also meant the reduced-motion switch (Phase 13 UIX-012) could not read `IsIndeterminate`. Found by the rendering tests (they were red on every row); green after the change.
2. `Restaurant_Pos/src/HotelPOS.Desktop/Modules/Dashboard/DashboardViewModel.cs` (`ConfirmTicketPickupAsync`, waiter home): the refusal message was set and then cleared by the `RefreshAsync` that follows, so a refused Confirm pickup showed nothing. The message is now set after the refresh. Found by a new test written red first (`WaiterHomeTests.ConfirmPickup_WhenTheServerRefuses_ShowsWhy`).

## Per-screen render results (ScreenRenderingTests)
- Before: 13 KeyScreens rows and the all-screens test red; after fix 1 all green. `AllScreens_RenderWithoutXamlOrBindingErrors` renders 92 screens (88 existing + 4 added below): first-run, login, change password, admin dashboard, users, settings, templates, this terminal, floor tables/sections/plan, menu hub (items, categories, modifiers, taxes, stations), devices, backup, roles, audit, billing queue and cashier workspace (queue, bill, payment, paid, 1366 collapsed), closed bills, shifts and the shift panels (open, close, handover, force close at 1092x614@120 and 1920x1080@96), day end (checks, summary, done), day end history, GST, period close, expenses, reservations, KDS, completed orders, kitchen stock, order builder (seats), table map/details, reports, print log, printers. No XAML load failure and no other binding error on any of them. `KeyScreens_RenderAtSupportedResolutionsAndDpi` (rows from 1024x768 up to 3840x2160 at 96-192 DPI) green after fix 1.
- Added to the render pass: `64b-outstanding` (Outstanding screen, no render check before), `37b-cashier-refunds-filter`, `37c-cashier-shift-tab`, `37d-cashier-handover-tab` (row template of the new tabs), and the Day End summary DTO now carries adjustments, the bridge and an outside-any-shift amount so those three cards render with data (they were hidden because empty).
- Not verified by any test: how any of this LOOKS (clipping, spacing, contrast). The checks are "loads, binds, fits the measured width"; there is no screenshot comparison.

## Tests added (92)
All of them pin behaviour that already existed unless marked "red first". None was a failing test that I then "fixed" by changing the test.
- `Billing/CashierMoneyActionsTests` (19): reversal rows shown and not reversible, reverse needs the permission or the approval-only capability, Reverse asks why then sends payment/reason/row version, no reason = no call, approval retry with token bound to the bill, line discount (10% / 25 / 0 removes without reason, nonsense refused, only while Open and only with `bill.discount`), `bill.pay` capability on/off/absent list, stacked layout threshold (`IsStacked`).
- `Billing/CashierWorkspaceTabsTests` (12): Refunds tab, Shift tab (no shift, shift opens under the tab, only for `shift.operate`), Active / Held / Hand over rows and chips, row actions (resume held in the builder, dine-in opens its table), Hand over (prompt, kitchen call, refresh, cancelled, role without `kitchen.handover`), notification opens Hand over, kitchen-event strip (newest first, max 6), Quick bill navigation.
- `Orders/QuickBillTests` (2) + `Orders/FrequentChipTests` (3): Quick bill lists only no-kitchen items and categories, ordinary builder badges them; Frequent chip (server order, unknown ids dropped, absent on an older server), Favourites chip (pinned first, then most ordered).
- `Cash/DayEndSummaryAndOutstandingTests` (15): sales/bridge/adjustments/exceptions cards (labels, signs, zero lines hidden, over/short shifts, clean day, pre-Phase-18 snapshot), Open outstanding, Outstanding screen (oldest first, age words, totals, search, empty, wrong date range), per-method reconciliation (other methods beyond UPI/Card, warnings, blank boxes not sent), tolerant decimal parsing in count boxes, UPI/Card short/excess badges.
- `DeviceEnrolmentTests` (8): secret issued once is kept in the secure store (never the settings file) and sent at the next sign-in, the two refusal messages, Devices Reset secret (confirm, call, success + reload, declined, server refusal, needs a selection).
- `Kitchen/CompletedOrdersTests` (10): pickup kind wording for all four kinds, amendment history (oldest first, in words, written off), fallback when the server cannot list them, no call when no changes, reprint reason.
- `Orders/WaiterHomeTests` (8): groups / kitchen / ready / held / free tables and the summary line, resume held, continue group, Confirm pickup (and refusal; **red first, production fix 2**), pickup history (own tickets only, optional), drafts on the home with Retry / Check status and guarded Discard.
- `Printing/PrinterSettingsViewModelTests` (9): per-station kitchen printers (order, saved ones shown, save writes/removes, bad port refused, station list unavailable), cash drawer option only for thermal receipt/invoice printers and connector 0/1.
- `Orders/CancelItemDispositionTests` (6): Restock/Waste prompt on cancel of a not-started line (Restock default, Waste, keep), started dish gets only the reason prompt and goes through amend with approval, uncancellable line asks nothing.
- Asserted indirectly only: KDS pickup kind (wording is in Completed list tests; the KDS flash for uncollected tickets has no test).

## Still failing
None. (Run `p19-desktop-final.log`: 709 passed, 0 failed, 2 skipped.)

## Suspicious things (not fixed, not hidden)
1. **`DayEndSummaryDto.Exceptions` is never read by the Desktop** (Phase 49 BD-30: one row per payment taken without a shift, with cashier and approver). The Day End exception card is derived from the aggregate `Reconciliation.OutsideAnyShiftNet` and the shift variances, so the manager sees a total but not which payments or who approved them. This is a gap, not a crash; a card from `s.Exceptions` is a small follow-up.
2. The 3-run-limit meant the "per-method reconciliation" Close/Force-close API path (the request actually carrying `MethodReconciliations`) is tested only at the panel level (what the panel exposes), not through `ShiftsViewModel`/`ShiftBarViewModel` submit.
3. `CashierWorkspaceViewModel.Rows` for Active/Held/Hand over are filled only when `ICashierWorkspaceApi` is registered; the render test environment does not register it, so those three tabs render empty there (the row template is exercised by the Shift tab only).
4. Table-map and `PrintQueue` tests now depend on short real-time waits (coalescing 250 ms, up to 2 s polling); they are deterministic but a heavily loaded machine could in theory exceed the 2 s.
5. The Outstanding screen is reachable only from the Day End summary (not a sidebar module); the new render test builds it directly, so the navigation hop is covered by `OpenOutstanding_GoesToTheOutstandingScreen` only at the view-model level.
6. Visual quality, light/dark and high-contrast themes, and the 960x600@200 layouts were not looked at; only loaded/bound/measured.
