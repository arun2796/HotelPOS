# Phase 19, Test Wave B: HotelPOS.Client.Tests (worktree HotelPOS-t-client, branch feature/t-client, from 9940fec)

Logs in this folder: `p19-client-run1.log` (first full run, untouched code), `p19-client-run2-filtered.log`, `p19-client-run3-filtered.log`,
`p19-client-run4-filtered.log` (filtered re-runs), `p19-client-run2-full.log` (second full run, with the new tests, 6 of my own new tests failing), `p19-client-final.log` (third and last full run).

## Counts
| | Total | Passed | Failed | Time |
|---|---|---|---|---|
| Before (run 1, untouched code at 9940fec) | 376 | 360 | 16 | 4 m 02 s |
| After (final full run) | 480 | 479 | 1 (flaky test, see below) | 4 m 50 s |

104 tests added (480 - 376). Full runs used: 3 (run 1, run 2, final). Nothing skipped, no assertion deleted, no test removed, no production code changed.

## Failures of run 1, grouped by root cause
(a) = the test encoded old behaviour a later phase changed on purpose; (b) = real bug; (c) = unclear.

| # | Root cause | Tests | Kind | Fix |
|---|---|---|---|---|
| 1 | Phase 12: the Print KOT button follows the `print.kot` permission, not the role name; the test sign-in gave no permissions | `PrintKotButtonTests` x7 (4 roles, click, popup blocked, failed fetch) | (a) | the test user holds `print.kot` unless the role is Cashier (the Cashier-hidden test is unchanged and still passes) |
| 2 | Phase 15: the waiter Home page confirms pickups with a toast, so `ToastService` is injected; three fixtures did not register it | `WaiterHomePageTests` x2, `AccessibilityFollowUpTests.HomePage_ShowsSkeleton...` | (a) | fixture registers `ToastService` |
| 3 | Phase 12: recall is `kitchen.recall` (not part of `kitchen.operate`); the kitchen test user lacked it | `KitchenBoardTests.EachStatus_OffersItsOwnBigButtons` | (a) | test user gets `kitchen.recall` |
| 4 | Phase 12: Serve and Confirm pickup need `kitchen.pickup` (default Waiter and Manager roles hold it, Cashier does not) | `WaiterScreensTests.Details_ActionList_...(Ready)`, `Details_ConfirmPickup_...(Waiter, Manager)` | (a) | default waiter fixture holds `kitchen.pickup`; the role test grants it only to the roles that should be offered the button (Cashier still gets none) |
| 5 | Phase 13: chair nodes draw a `StatusChip`; wording is `StatusStates.For(ChairStatus)`: "Awaiting bill", "Paid, seated", Cleaning icon `sparkles` (was "Awaiting Bill", "Paid, still seated", `clock`) | `Builder_ActiveTableOrder_...`, `ChairChips_ShowPaidSeated...` | (a) | expected text and icon updated, same assertions otherwise (see suspicious item 1) |

No (b) and no (c) among the 16: every failure was a test fixture or expectation behind a deliberate change.

## Production code changed
None. No real bug found in the new client code by the existing or the new tests.

## Tests added (104), all in `Restaurant_Pos/tests/HotelPOS.Client.Tests`
- `StatusChipTests` (28 cases): all 12 states render icon + label + `data-state` + `st-<slug>` class + tone class (theory over `StatusState`); 12 distinct labels and slugs; table, chair (all 6) and domain-status lookups; a status with no state keeps tone colours and still shows icon and words; Compact keeps words as title and text; `StatusBadge` is the chip; every floor-map tile carries a compact chip.
- `ShellModeAndBackTests` (31 cases): `ShellModes.FamilyOf/ForRoute/MayOpen/CanSwitchTo` (manager follows the screen, neutral pages keep the last shell, menu-admin gate for the four permissions, cook not offered the floor); `MainLayout` route guard ("Not available for your role" replaces the page, link home is `home` or `kitchen`), manager gets kitchen bar on `/kitchen` and waiter bar on `/tables`, Settings keeps the shell, More sheet offers "Kitchen view" and "Menu setup" only with the right permissions; Back stack: LIFO close, disposed layer leaves the stack, an open `BottomSheet` and the kitchen overflow menu are on the stack and Back closes them, Waiter-view link in the kitchen menu.
- `KitchenRecallApprovalTests` (7): no recall button without `kitchen.recall`; no sheet when no approval is needed; APPROVAL_REQUIRED opens the approval sheet, the password goes only to `api/auth/approval`, the repeated recall carries the token; wrong password, locked approver, refused token keep the sheet with a message; cancel recalls nothing more.
- `WaiterScreensTests.AndroidWave` (20): server capabilities decide the action list (grant only `serve` -> only serve, none -> only the table-level merge, no endpoint -> local rule); withdraw-bill and add-supplemental buttons follow the capability; withdraw asks for a reason and posts it; amend of a started dish needs a reason, has no Restock/Waste choice, opens the manager approval sheet and repeats with the token (password sent once); wrong manager password keeps the sheet; amend of unstarted food sends Restock / Waste / nothing (theory), same for cancel-line and cancel-order; change seats (reason `Moved`, remove 51, add 53, row version), a party keeps at least one chair, not offered without `orders.create`.
- `WaiterScreensTests.WindowedMenu` (3): 600 dishes build fewer than 200 cards, no "Show more", row height and column count come from the page; search finds a dish far below the window; a small menu shows every dish.
- `MenuAdminTabsTests` (11): tabs follow `menu.manage` (Dishes, Options), `billing.setup.manage` (Taxes), `menu.stations.manage` (Stations), `import.run` (Import); no permission = refusal and no API call; a taxes-only user opens on Taxes and never reads dishes; each tab opens its own panel.
- `KitchenUncollectedAndMotionTests` (4): uncollected and flash classes on the ticket card; kitchen.css has a reduced-motion rule that keeps a static outline; tokens.css reduced-motion block zeroes motion tokens, animation, transition and smooth scroll; every css file that animates mentions reduced motion.

Already covered by existing, now green tests (no duplicate written): draft statuses Unsent / Waiting for confirmation / Failed with Retry and Check status (`WaiterPendingDraftScreensTests`), Print KOT, Home activity, floor map, joined tables, chair picker.

Red/green honesty: the new tests were written against the production code and were green on it once their own fixture mistakes were fixed (run 2 had 6 failures, all mine: an `Input` on a `@bind` textarea, the table-level "merge" action I forgot, a fixture table with two bill letters that hides the order, the fixture's empty `DisplayName`). They were not run against a broken build, so none is proven to fail without its feature, except `ChairChips`/`Builder_ActiveTableOrder` style checks which came from real run-1 failures.

## Still failing
None in the final run.

## Suspicious things (not changed)
1. Chair wording is inconsistent inside one component: the chip says "Paid, seated" / "Awaiting bill" (`StatusStates.For(ChairStatus)`), while `ChairPicker`'s legend, `ChairDto.StatusLabel` and `ChairTapRouting` messages still say "Paid, still seated" / "Awaiting Bill". Decide one wording (Contracts, shared with Desktop).
2. `OrderItemDto.DisplayName` defaults to empty and the client prints it as is (sheet titles, approval text "taking  off the order"). If an older server or a code path leaves it empty the waiter sees blank dish names; a fallback to `ItemName` would be cheap.
3. The `Amend` Restock/Waste choice travels as an extra JSON property (private record in `WaiterApi`); the tests prove the client sends `disposition`, not that the server reads it (pcg-android dependency 1).
4. `ShowChangeSeats` and the other order buttons fall back to the local rule when the capabilities call fails, so an older server shows buttons the server may refuse; by design (ruling in Phase 12), but then the server's answer is the only guard.
5. The test fixture `WaiterScreensTests.Detail()` has no `DisplayName`, which is why several older tests never noticed item 2.
6. bUnit cannot measure real widths: the windowed menu test proves only that rows are built lazily and that the page passes `--menu-row-h` and `--menu-cols`; the column count from `menugrid.js` (ResizeObserver) and the real scroll are NOT VERIFIED (no device or emulator).
7. Not covered by any test here (needs a device or WPF): IME resize, pinch zoom compensation, edge-to-edge insets, the real hardware Back button of the Android activity (only `ShellState.HandleBackAsync` is tested), the persistent menu cache file.

## The one failure left in the final full run (a flaky test, now fixed)
`WebUiFixTests.RequestBill_ReloadsTheTable_SoTheBannerAndStatusShowWithoutAnotherTap` failed once in the third full run
(`UnknownEventHandlerIdException`: the test found the "request-bill" button, the order capabilities arrived and re-rendered the list, then it clicked the
stale handler). It passed in run 1, run 2 and four later runs of the whole `WebUiFixTests` class. Cause is the test (Find and Click not on the renderer's
thread), not the page; fix: `await page.InvokeAsync(() => page.Find(...).Click())`, same assertions. The three allowed full runs were used up, so the
fixed test is proven only by the four green class runs (`p19-client-run4-filtered.log` covers the earlier fixes; the class runs were not logged to a file).
Expected state after a fourth full run: 480 passed, 0 failed.
