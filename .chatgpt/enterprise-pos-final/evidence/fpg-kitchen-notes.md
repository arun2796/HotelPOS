# FPG-KITCHEN notes (branch `fpg/kitchen`, worktree HotelPOS-fpg-kitchen, from 751edf8)

Owner decision applied: **PAYMENT NEVER CONFIRMS PHYSICAL FOOD COLLECTION** (register row BD-04b in 38; BD-04 marked superseded).

## Commits
- `b9fb79a` fix(kitchen): payment never confirms food collection (BD-04b); order notes on the kitchen ticket
- `f1ff78a` fix(kitchen): order-level cooking note on the kitchen board card (web/Android and WPF)
- `7a0bfd6` test(kitchen): additional ordering and recovery scenarios, settlement x kitchen over HTTP
- `9ae79b3` test(kitchen): Day End and dashboard tests pick the food up before settling (BD-04b)
- final docs/evidence commit follows this file (see `git log`).

## Fixes (all test-first; RED logs `fpg-kitchen-red-app.log`, `fpg-kitchen-red-client.log`)
1. `BillWorkflow.SettleAsync` no longer closes Ready tickets; `KitchenOrder.CloseOnSettle` deleted; `PickupKind.SettledHandover` stays in the enum (comment marks it legacy; old rows untouched and still displayed). The order is `Completed` only through KitchenSync / `SettleAsync` when it is paid AND no ticket is open (setting `AutoCloseOnFullPayment`, default on). The `PublishTicketsAsync(closed)` event after settle is gone (nothing closes).
2. `GetWaiterHome` read tickets only from non-Paid orders, so a paid order's New/Preparing/Ready food vanished from the waiter's pending/ready lists. Tickets now come from every own order that is not Completed/Cancelled.
3. `Capabilities.ForOrder`: `Serve` required `CanModify` (false once Paid), so a paid order offered no pickup. It now follows `PickupPolicy` (kitchen.pickup + owner or orders.edit.any), the same rule `ServeOrder` enforces.
4. Cooking notes: `KitchenTicketDto` had no order-level note, so the board card showed item notes only (the KOT print already had `OrderNotes`). Added `KitchenTicketDto.OrderNotes` (filled in `KitchenTickets.ToDto`), shown on `TicketCard.razor` (Client.Shared: web + Android, `data-testid=ticket-order-notes`) and on the WPF KDS card (`TicketCardViewModel.HasOrderNotes/OrderNotesText`, `KitchenDisplayView.xaml`). This is the cause of the emulator observation ('no_ice' typed in the review sheet was stored on the order and printed, but not on the board card; only the detail pane read it).
5. Kitchen board / counter list / monitoring queries were already status-agnostic (no Paid filter): `ListKitchenTickets`, `GetCashierWorkspace`, `GetKitchenMonitoring`, `NotifyUncollectedTickets` need no change (pinned by tests).
6. Additional ordering / recovery: **no product bug found**; the existing ORD-001 design (OrderBatchKeys, Order.IdempotencyKey, key check before the state check) held in every scenario tried.

## Tests added
- Application `SettleKitchenMatrixTests` (12): dine-in paid before accept / while preparing / when Ready / after pickup; partial payment then pickup then rest of payment; refund after pickup; two tickets one order; takeaway paid-when-Ready then counter handover (kitchen role refused), handover before payment, paid before cooked; dine-in ticket cannot be counter-handed-over; no path produces SettledHandover. Also pins waiter-home ReadyTickets, Serve capability, cashier refused pickup, cashier workspace counter list.
- Application `KitchenNotesTests` (4): order + item notes on board DTO, single ticket and KOT document; no-note order; additional batch keeps its own item notes and the order note; held order edited then sent, and takeaway.
- Application `AdditionalOrderingRecoveryTests` (10): Idli+Dosa -> Dosas -> Coffee (one order, one bill, 3 KOT batches, stock exact); retry of an append key after the bill request and after full settlement/completion; rejected attempt does not burn the key then retry twice; create retried after restart; two waiters creating at once for one table; two simultaneous appends + retries; append by state (withdraw-bill path with one live bill; part payment -> supplemental order with its own KOT/bill and retry; full settlement with food still on the pass -> supplemental order, parent completes on its own pickup).
- Api `KitchenSettlementApiTests` (2): dine-in paid Ready food stays on the board, cashier 403, waiter list + Serve capability, waiter pickup completes the order; takeaway paid Ready food on the counter list, kitchen 403, counter handover completes the order.
- bUnit `KitchenBoardTests.OrderLevelCookingNote_IsOnTheBoardCard_WithoutOpeningTheDetail`; Desktop `ACardShowsTheOrderLevelCookingNote_AndNothingWhenThereIsNone` (Desktop test not seen RED separately: it needed the new member to compile; filter run green).
- Domain: `ANotReadyTicket_CannotBePickedUpOrHandedOver` (theory x3) and `AKitchenTicketHasNoSettlementClose_OnlyPickupOrHandoverCompletesIt`.

## Existing tests changed (old rule) and why
- Domain `KitchenTests`: `CloseOnSettle_LeavesNewAcceptedAndPreparingTicketsOpen` (theory), `CloseOnSettle_RecordsSettledHandover`, `CloseOnSettle_ClosesAReadyTicketAsHandedOver` removed/replaced (method no longer exists).
- Application `SettleKitchenTests`: `SettlingADineInWithReadyFood_ClosesTheOrderAndTheReadyTickets` -> `..._LeavesTheReadyTicketOpen_AndTheOrderPaid_UntilPickup`; `PickedHistoryForWaiter_ExcludesSettledHandovers` now writes the legacy SettledHandover row with SQL (nothing produces it any more) and keeps the filter assertion.
- Application `DayEndTests.SettledDayAsync` and `ReportTests.Dashboard_SummarisesTheDay_AndWaitersSeeTheirOwnFigures`: the waiter now picks the food up before the bill is settled (payment no longer closes Ready tickets; Day End correctly refuses to close over an uncollected ticket).
- Doc 07: Ready->Completed `CloseOnSettle` row rewritten as REMOVED (BD-04b); Bill settled / Billed->Paid rows. Doc 38: BD-04 superseded, BD-04b added.

## Final runs (logs `fpg-kitchen-full-*.log`)
Domain 811/811; Application 588 run: 585 passed + the 3 above failed on the old rule, fixed afterwards and re-run by filter (DayEnd + Report tests, 31/31 green; the full project was not re-run, per "once"); Api 318/318; Client 481/481. Desktop project not part of this brief; the only Desktop test touched passed by filter (KitchenDisplayViewModelTests 11/11). WPF/XAML change not eye-checked.

## Rulings (what — why — cost if wrong)
- Ruling: keep `AutoCloseOnFullPayment`: when off, a paid + fully picked order is not auto-completed — it is the existing "cashier closes manually" switch, the owner's decision talks about the default behaviour — cost: with the setting off an order can stay Paid after pickup.
- Ruling: order-level note is shown on every ticket of the order, not only on the batch it was typed with — there is no per-ticket note column and no migration was allowed in this lane — cost: the note repeats on later batches' cards.
- Ruling: appended batches carry item-level notes only (the review sheet shows "Order notes" only for a new order, `AppendOrderItemsRequest` has no Notes) — adding a field is a contract change for all clients — cost: a waiter cannot add a new order-level note while adding to a running order (item notes still work).
- Ruling: `Serve` capability follows `PickupPolicy` (owner or orders.edit.any) instead of `CanModify` (which also includes "any waiter may edit") — the server refuses anyone else, so the button should not be offered — cost: with `AllowAnyWaiterToEditOrders` another waiter no longer sees Serve (the server already refused them).
- Ruling: takeaway pickup by a waiter (`Complete`) stays allowed as today; counter handover is the cashier/manager action (`kitchen.handover`, `Kitchen.AllowCounterHandover`) — the decision says "per existing permissions" — cost: a takeaway can still be marked picked by its waiter.
- Ruling: restart mid-append is simulated by a fresh DI scope/DbContext per request plus a rejected (rolled back) attempt — all idempotency state is in the database (OrderBatchKeys, Order.IdempotencyKey), nothing in memory — cost: a real process kill during COMMIT was not exercised.
- Ruling: Day End keeps blocking on uncollected tickets of paid orders — it already counts open tickets, and BD-04b makes that the correct outcome — cost: staff must pick up or override with a reason before closing the day.

## Not done
- `GetMyTables` (waiter "my tables" cards) still lists only non-Paid orders, so a paid order's waiting food shows on the waiter home / Serve action but not on a table card once paid (floor lane touches that file; left to avoid a conflict).
- Android `TableDetailsPage` Serve button not exercised for a paid order on a device/emulator; WPF KDS note row not eye-checked; no screenshots.
- Full Desktop test project not run. `PickupKind.SettledHandover` strings in `KitchenRules` / `CompletedOrdersViewModel` kept for old rows.
- Doc 03/28/31/32/33/39 untouched (integrator): suggested lines — KIT-002/BIL-001 reworked by BD-04b; `KitchenTicketDto.OrderNotes` is an additive contract field (no migration).
