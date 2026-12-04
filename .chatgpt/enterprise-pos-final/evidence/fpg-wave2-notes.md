# FPG wave 2 notes (branch `fpg/wave2`, worktree HotelPOS-fpg-wave2, from 221e23b)

Scope: two small code gaps left by wave 1 (kitchen: waiter table cards skipped Paid orders; floor: no UI for waiting-list promotion).

## Commits
- `87d42bd` fix(floor): paid parties keep their waiter table card and chair links until pickup and Departed (BD-04b, BD-29)
- `6c4d034` is the next line; `2a9b801` test(floor): Api My Tables tests follow BD-29
- `6c4d034` feat(floor): waiting-list promotion button on the Desktop reservations screen and the Android/web table page (BD-32)
- final docs/evidence commit follows this file (see `git log`).

## Fixes
1. `GetMyTables` (waiter table cards, Desktop My Tables + dashboard, Android/web Home + Tables "My tables") dropped every Paid order. The waiter's own Paid/Completed order now stays on the card while a kitchen ticket is New/Accepted/Preparing/Ready OR its party still holds active chairs (BD-29: only Departed frees them). Once food is picked up and the party is Departed the card goes. Another waiter never gets the card. Both clients render the DTO unchanged, so the fix is server-side.
2. Same query: a settled bill of a paid order read as "Bill requested" (red chip, counted in `BillRequestedCount`). Paid/Completed orders and their bills are now excluded from the bill-request status.
3. Table map and table detail (`GetTableMap`, `GetTable`): chairs of a paid party (PaidSeated) had no `ActiveOrderId`, so tapping them only showed "Paid, still seated" and a waiter coming from the card could not reach the paid order to Confirm pickup or Mark departed. They now carry the paid order (new `PaidSeatedHolders` helper; bill letters, running totals and active-order lists are untouched). `BillLetterHelper.ApplyPrivacy` now also masks PaidSeated chairs from other non-desk waiters (it only masked Occupied/AwaitingBill, which would have leaked the new link).
4. Waiting-list promotion (BD-32, `POST api/reservations/waitlist/promote/{tableId}`, permission `reservations.manage`):
   - Desktop reservations screen: table picker + "Seat next waiting party" (visible/enabled for Admin, Manager, Waiter, Cashier = the roles holding reservations.manage; same gate as the screen's existing `CanManage`). `IReservationsApi.PromoteWaitlistAsync`. Success toast names the party, size and table; failure shows the server message ("No waiting party fits the N free chairs of table T07.") with a fallback if empty.
   - Android/web (Client.Shared `TableDetailsPage`): "Seat next waiting party" row shown when the signed-in user holds `reservations.manage`, the table is not a joined companion, and it has a free chair. `WaiterApi.PromoteWaitlistAsync`; same messages via toast.

## Tests added
- Application `WaiterTableCardsAfterPaymentTests` (7): paid order with Ready food keeps its card (ready items, no bill chip); paid and picked up but still seated keeps the card until Departed; food out then pickup then Departed (card follows each step); card only for the owning waiter; paid party beside another group (one card, both orders, unpaid group primary); PaidSeated chairs lead to the paid order on map and detail (and tap routing = OpenGroup); masked from another waiter, open for the desk. RED first (5 then 2 failures, logs `fpg-wave2-red-cards.log`, `fpg-wave2-red-chairs.log`); green `fpg-wave2-green-cards.log`, Floor filter 191/191 `fpg-wave2-green-floor.log`.
- Client bUnit `WaiterScreensTests.Waitlist.cs` (4): button calls the promote route and confirms who was seated; no-party-fits shows the server reason; hidden without reservations.manage; hidden when no free chair. RED seen by temporarily forcing the button off (2 failed, `fpg-wave2-red-client-waitlist.log`), green 4/4.
- Desktop `WaitlistPromotionViewModelTests` (8): four promotable roles seat the next party on the chosen table; server reason shown; empty message fallback; nothing sent without a table; Kitchen role cannot promote and the API is never called. Written together with the members (they do not compile without them), so RED was compile failure only. Green 8/8 `fpg-wave2-green-desktop-waitlist.log`.

## Existing tests changed
- Api `FloorOverviewApiTests.MyTables_IsolatesByAuthenticatedWaiter_UpdatesOnTransfer_AndDisappearsOnSettle` and `FullBusinessDayScenarioTests.ScenarioH_...`: both asserted that a settled table vanishes from My Tables at payment (the old rule). Now they assert the card stays (status Completed: paid and food picked up; no bill chip) and disappears after the waiter marks the order Departed (`POST api/orders/{id}/departed`). BD-29 driven, assertions not weakened.

## Rulings (what - why - cost if wrong)
- Ruling: a paid order stays on the waiter's card only while food is open or chairs are held (not for any Paid order of the day) - BD-04b / BD-29 say pickup and Departed are the exits - cost: a paid order with no chairs (keypad table without chairs) and no open ticket leaves the card at payment, as before.
- Ruling: only the waiter's OWN paid orders are loaded for the card (`WaiterId == me`), so another waiter's paid order does not count in "other waiter orders" - keeps the query small, the owner decision is about the waiter picking up their own food - cost: `HasOtherWaiterOrders` ignores other waiters' paid parties.
- Ruling: `ActiveOrderCount`/`PrimaryOrderStatus` include the paid order (it is still a live party); the primary order is still the most urgent one, a paid order ranks last - cost: a card with only a paid order shows status Paid and "1 active order".
- Ruling: a settled bill is not a bill request, so the card shows no bill chip for paid orders - cost: none visible, `BillRequestedCount` is lower than before for paid parties.
- Ruling: PaidSeated chair privacy added in `ApplyPrivacy` - otherwise the new order link would be readable by every waiter - cost: another waiter tapping a PaidSeated chair sees only "Paid, still seated" (the same as Occupied chairs).
- Ruling: no waiting-list screen exists on either client (no list, no add), so the promote action is a button next to a table choice, not a row action on a waiting party - the brief only asked for the promote button and a list/add UI is a larger feature - cost: staff cannot see who is waiting before pressing it; the toast names who was seated.
- Ruling: on Android the action lives on the table details page (where waiters seat reservations), only while a free chair exists - there is no reservations page on Android - cost: it is not offered for a table with no free chairs even if a smaller party could be seated after a chair is released.
- Ruling: Desktop gate reuses the screen's role set (Admin/Manager/Waiter/Cashier) instead of a permission lookup, because the screen has no permission API and `RolePermissionMap` grants `reservations.manage` to exactly those roles - cost: a custom role mapped with reservations.manage but none of those roles would not see it (the same limit as the whole reservations screen).
- Ruling: Android `HomePage.BuildFallbackTables` (used only when `/api/tables/my` fails) still builds cards from non-Paid active orders - the fallback is a degraded offline view - cost: while the server query is down, a paid party's card is missing.

## Not done
- No screenshots, no WPF eye-check of the new reservations buttons, no device/emulator run of the table page.
- No waiting-list list/add UI on either client (the add and list routes exist on the server).
- Doc 03/07/28/31/32/33/38/39 untouched (integrator): suggested line for 38 - BD-32 now has a UI (Desktop reservations screen, Android/web table page); GetMyTables follows BD-04b/BD-29.

## Final runs
Logs in this folder: `fpg-wave2-application-full.log`, `fpg-wave2-api-full.log`, `fpg-wave2-client-full.log`, `fpg-wave2-desktop-full.log` (plus red/green/refix logs).
- Domain: not run (no Domain change; wave-1 gate 813).
- Application: 640 run, 640 passed (633 + 7 new; one 53-minute run, machine busy).
- Api: first full run 338 run, 335 passed, 3 failed: the two old-rule tests above (fixed, 2/2 green by filter, `fpg-wave2-api-refix2.log`) and `OrdersApiTests.CreateSubmitAppendCancel_PublishesEveryEventToOtherTerminals` (realtime event-sequence timing; unrelated to this change, green on rerun, `fpg-wave2-api-refix.log`). The full Api project was not re-run after the test fixes (run once, per brief).
- Client: 489 run, 489 passed (485 + 4 new).
- Desktop: 726 run, 723 passed, 2 skipped, 1 failed = `ScreenRenderingTests.AllScreens_RenderWithoutXamlOrBindingErrors` hit its own 180 s timeout at screen 23 (machine slow: that test alone takes 145 s); rerun alone passed (`fpg-wave2-desktop-render-rerun.log`). 716 + 8 new = 724 passed + 2 skipped as expected. The new reservations controls are inside that render test (it opens the reservations screen), but the XAML was not eye-checked.
