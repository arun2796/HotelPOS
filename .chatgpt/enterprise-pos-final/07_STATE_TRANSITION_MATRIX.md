# 07 State Transition Matrix

Read from the code on 2026-12-02 (branch `feature/enterprise-restaurant-pos-final`); kitchen-ticket and table sections updated at the Phase 3 gate. Persisted enum ints are
never renumbered; only appended. **Pinned by tests**: the Order and Kitchen-ticket tables below are enumerated pair by pair in
`tests/HotelPOS.Domain.Tests/StateMachines/TransitionMatrixTests.cs`. A code change without a change here (and in that file)
fails the build. The other machines are documented from the code but not yet pinned pair by pair (see "Pinning" at the end).

Roles: A = Admin, M = Manager, C = Cashier, W = Waiter, K = Kitchen. `perm` = server policy. "Event" = SignalR event raised after commit.

---

## 1. Order (`OrderStatus` 1-11, `OrderStateMachine.CanTransition`)

Persisted: Draft=1, Submitted=2, Accepted=3, Preparing=4, Ready=5, Served=6, BillRequested=7, Billed=8, Paid=9, Completed=10, Cancelled=11.

**Kitchen band** = Submitted, Accepted, Preparing, Ready, Served. The status inside the band is *derived* from the tickets
(`OrderStatusDeriver`), so any move between two band states is allowed in both directions (Ready -> Preparing on recall, Served -> Preparing
on an appended batch). No command sets these directly except Submit.

| From | To | Trigger | Who | Side effects |
|---|---|---|---|---|
| Draft | Submitted | `POST orders/{id}/submit`, create-with-submit | perm `orders.create` (W, C, M; A excluded) | items Draft->Sent, tickets created per station/seat, stock deducted, table follows, events |
| Draft | Cancelled | `POST orders/{id}/cancel` | owner or M | items cancelled, chair links released, table recomputed; also by the server when a draft hold expires with nothing ordered (Phase 4 T6: `ExpireDraftHoldsCommand`, reason Expired) |
| Submitted / Accepted / Preparing / Ready | Cancelled | `POST orders/{id}/cancel` | Submitted/Accepted: owner or M. Preparing/Ready: M with reason (`OrderStateMachine.CanCancel`) | tickets cancelled, stock restocked only for unprepared items (BD-21), chairs released |
| Submitted, Accepted, Preparing, Ready, Served | any other member of the band | ticket change (`KitchenSync.Recompute`), appended batch | kitchen.operate / orders.create | derived; `ServedAt` stamped on entry to Served |
| Ready / Served | BillRequested | `POST orders/{id}/request-bill` (dine-in; takeaway/delivery may request from any band state) | W, C, M | chairs -> AwaitingBill, table Billing, bill created |
| BillRequested | Billed | bill finalized (`BillWorkflow`) | cashier flow | invoice number issued |
| BillRequested / Billed | Served | bill reopened or voided (`ReopenFromBill`) | `billing.operate` | order is re-derived from its tickets afterwards |
| BillRequested | Served | **withdraw the bill request** (`WithdrawBillRequestCommand`, `POST orders/{id}/withdraw-bill`, Phase 6): only while the bill is Open and unpaid; no approval | the owning waiter (or any waiter if the setting allows) or `billing.operate`; not while another counter has claimed the bill (a manager may take over, audited) | the Open bill is voided (reason kept), chairs AwaitingBill -> Occupied, table recomputed, `BillUpdated`/`OrderUpdated` (BillReopened) |
| Billed | Paid | bill settled (full payment) | `billing.operate` | chairs/table freed (Phase 4 changes this to PaidSeated), no ticket is touched by payment (BD-04b) |
| Billed | Cancelled | order cancelled with a finalized bill (`CanTransition` allows it; `CanCancel` returns NotCancellable for Billed, so no command reaches it) | -- | unreachable through the API |
| Paid | Completed | `Close` at settle when no ticket is open (`BillWorkflow`), `POST billing/{id}/close`, or when the last ticket finishes (`KitchenSync`) | billing.operate / system | `ClosedAt` |

**Adding items by state (Phase 6, AO3; no new order status).** Draft: change the draft's items. Submitted..Served: append a batch. BillRequested: refused `WITHDRAW_BILL_FIRST` (withdraw, then append). Billed with no payment: refused `INVOICE_FINALIZED` (manager reopens the bill). Billed with a payment, Paid, Completed: refused `ORDER_PAID`; more food goes on a **supplemental order** (`POST orders/{id}/supplemental`): a new order (Draft -> Submitted as any order) with `ParentOrderId` set to the paid order; the paid order, its bill and its payments never change. Cancelled: `ORDER_LOCKED`.

Not allowed (examples the test pins): Draft -> anything but Submitted/Cancelled; Served -> Cancelled; BillRequested -> Cancelled;
Paid -> Cancelled; Completed and Cancelled are terminal; no state moves back to Draft; a state never "moves" to itself.

## 2. Kitchen ticket (`KitchenOrderStatus` 1-6, `KitchenOrderStateMachine.CanTransition`)

Persisted: New=1, Accepted=2, Preparing=3, Ready=4, Completed=5, Cancelled=6. `Completed` is shown to users as "Picked".

| From | To | Domain method | Endpoint | Who | Side effects |
|---|---|---|---|---|---|
| New | Preparing | `Accept` (KT1: the one step), `Start` (old clients, same effect) | `POST kitchen/orders/{id}/accept`, `POST .../start` | perm `kitchen.operate` (K, M; A excluded) | stamps AcceptedAt/By and StartedAt; order -> Preparing; table follows; `OrderPreparing`. A repeat answers the ticket as it is |
| Accepted (legacy rows only) | Preparing | `Accept` or `Start` | same endpoints | kitchen.operate | keeps its AcceptedAt/By; StartedAt stamped now |
| Accepted (legacy rows only) | Ready | `MarkReady` | `POST .../ready` | kitchen.operate | ReadyAt; same as from Preparing. Nothing moves *to* Accepted any more |
| Preparing | Ready | `MarkReady` | `POST .../ready` | kitchen.operate | ReadyAt; `OrderReady` to waiter/cashier/manager; table Ready |
| Ready | Preparing | `Recall` | `POST .../recall` | perm `kitchen.recall` (K, M; never Admin) | **Phase 8 (coded, untested):** reason required (+ manager approval when `Kitchen.RecallNeedsApproval`); ReadyAt cleared; `RecallCount`, `LastRecallReason`, `LastRecalledAt` set; event `KitchenTicketRecalled` to the waiter + managers; audit with reason. No body (old clients) = fixed legacy reason |
| Ready | Completed | `Complete` (kind `WaiterPickup`; `ManagerOverride` is the Phase 8 manager path) | `POST .../complete`, `.../pickup`; bulk `POST orders/{id}/serve` (recorded as WaiterPickup until Phase 8 splits it) | complete/pickup: W, M. serve: orders.create | CompletedAt/By, `PickupKind`; order derived (all tickets done -> Served) |
| Ready | Completed | `HandOver` (kind `CounterHandover`) | `POST kitchen/orders/{id}/handover` (Phase 8, coded, untested) | perm `kitchen.handover` (C, M; never Admin) and setting `Kitchen.AllowCounterHandover`; takeaway/delivery orders only | same stamps; optional `CollectedBy`; event `KitchenTicketHandedOver`; an unpaid order may be handed over (Phase 9 ruling, shows "Payment pending") |
| Ready | Completed | ~~`CloseOnSettle`~~ REMOVED by BD-04b (FPG-KITCHEN) | bill settled | - | **Payment never confirms physical collection**: the method no longer exists and no `SettledHandover` is produced (the enum value stays, old rows untouched). A paid order with food still out stays `Paid`; the ticket stays New/Preparing/Ready on the kitchen board and the waiter / counter pickup lists until `Complete` or `HandOver`; the order becomes `Completed` (KitchenSync, `AutoCloseOnFullPayment`) only when paid AND the last ticket is picked or handed over. Pinned by `SettleKitchenMatrixTests` (payment before accept / preparing / ready / after pickup, partial payment, refund after pickup, takeaway handover) |
| New / Accepted / Preparing / Ready | Cancelled | `Cancel`, `CancelItem` (last item) | cancel order / cancel item / merge (cancelled source tickets only) | orders.create (+approval rules) | items marked cancelled, stock per BD-21 |

Not allowed (pinned): Completed and Cancelled are terminal; nothing moves to New or Accepted; Preparing -> Completed; New -> Ready/Completed; Accepted ->
Completed; Ready -> New/Accepted; nothing returns to New. Same-state moves are not transitions (`ChangeIdempotentAsync` answers 200 for a repeat).

## 3. Bill (`BillStatus` 1-4) and Payment (`PaymentStatus` 1-5, `PaymentRecordStatus` 1-3)

Bill: Open=1, Finalized=2, Settled=3, Voided=4. Payment status on the bill: Pending=1, PartiallyPaid=2, Paid=3, Refunded=4, Cancelled=5.

| Machine | From | To | Method | Who | Side effects |
|---|---|---|---|---|---|
| Bill | Open | Finalized | `Finalize` | `billing.operate` (C, M, W-on-own per BillingRoles) | invoice number; a zero total settles at once |
| Bill | Finalized | Settled | `AddPayment` reaching GrandTotal (or `Finalize` of a 0 total) | billing.operate | PaymentStatus Paid; claim released; order Paid; no ticket is touched (BD-04b); the order completes only when its last ticket is picked or handed over (see section 2 note) |
| Bill | Open | Voided | `Reopen` | billing.operate | PaymentStatus Cancelled; order back to Served |
| Bill | Finalized | Voided | `Void` (no payments yet) | billing.operate | invoice number retained |
| Bill | Settled | Settled | `Refund` (partial or full) | billing.operate (+manager approval rules) | PaymentStatus Refunded when refunds >= paid |
| Payment status | Pending | PartiallyPaid | `AddPayment` below total | billing.operate | |
| Payment status | Pending / PartiallyPaid | Paid | `AddPayment` reaching total | billing.operate | |
| Payment status | Paid | Refunded | `Refund` covering all paid | billing.operate | |
| Payment status | Pending / PartiallyPaid | Cancelled | `Void` / `Reopen` | billing.operate | refused when `PaidAmount > 0` |
| Payment record | Completed | Refunded | `MarkRefunded` when the full refundable amount is refunded | -- | |
| Payment record | Completed | Voided | payment filters treat Voided as not counting toward money (2B) | -- | |

Refused: Settled/Voided cannot be finalized, paid or voided; a Settled bill can only be refunded; payment on an Open bill ("Finalize first").

## 4. Cash shift (`CashShiftStatus` 1-4)

Open=1, HandedOver=2, Closed=3, ForceClosed=4.

| From | To | Method | Who | Side effects |
|---|---|---|---|---|
| (new) | Open | open shift | perm `shift.operate` | opening float |
| Open | Closed | `Close` | shift.operate (own shift) | closing count, expected cash, variance (approval above the threshold, BD-25) |
| Open | HandedOver | `HandOver` | shift.operate | count recorded; successor shift linked by `LinkSuccessor` (only a HandedOver shift) |
| Open | ForceClosed | `ForceClose` | perm `shift.manage` | reason mandatory |
| Closed / ForceClosed | Open | `Reopen` | shift.manage | closing count/expected/variance cleared |

Refused: HandedOver cannot be reopened; movements/close on a non-Open shift.

## 5. Chair (`ChairStatus` 1-6)

Free=1, Occupied=2, AwaitingBill=3, Cleaning=4, Reserved=5, PaidSeated=6 (Phase 4, appended). `IsInUse` = Occupied, AwaitingBill or PaidSeated.

| From | To | Method | Trigger | Notes |
|---|---|---|---|---|
| Free / Reserved | Occupied | `Occupy` | order created with chairs, seat party (Reserved only for its own booking: Phase 4 T4) | Occupied again is a no-op; AwaitingBill, PaidSeated and Cleaning refused (409) (Phase 4 T1: Cleaning no longer allowed) |
| Occupied / AwaitingBill | AwaitingBill | `MarkAwaitingBill` | bill requested | from Free/Cleaning/Reserved refused |
| AwaitingBill | Occupied | `ReturnToOccupied` | requested bill reopened (Phase 4 T4; before it the reopen failed with 409) | any other status refused |
| Occupied / AwaitingBill / PaidSeated | PaidSeated | `MarkPaidSeated` | bill paid (Phase 4 T2) | guest still sits; link stays active |
| PaidSeated / Free / Reserved | Cleaning | `MarkCleaning` | group departed with `Floor.CleaningRequired` | refused while Occupied/AwaitingBill |
| Cleaning | Free | `MarkClean` | someone marks it clean | refused from any other status |
| (inactive) | -- | `Chair.Deactivate` / `Reactivate` | table capacity cut or raised (Phase 4 T8): seats above the capacity are switched off (`IsActive=false`, status Free), never deleted; refused while a chair is in use | an inactive chair is not listed, seated, reserved or allocated; its `OrderChairs` history stays |
| any not in use | Reserved | `Reserve` | reservation sync | refused while in use |
| any | Free | `Release` | order cancelled, payment when `Floor.ReleaseChairsOn=Payment`, group departed (no cleaning), reservation released | payment with the default `Departure` mode moves to PaidSeated instead (Phase 4 T2) |
| PaidSeated / Occupied | Free / Cleaning | `MarkDepartedAsync` | `POST api/orders/{id}/departed`, or the 60 s sweep after `Floor.PaidSeatedReleaseMinutes` | only the departing group's chairs; link released with reason Departed |

## 6. Table (`TableStatus` 1-8)

Available=1, Occupied=2, Ordering=3, Preparing=4, Ready=5, Billing=6, OutOfService=7, Cleaning=8 (Phase 4, appended; derived by `TableOccupancy` from Task 2).

| From | To | Method / writer | Trigger |
|---|---|---|---|
| Available | Occupied | `Occupy` | seat guests (needs capacity) |
| Occupied | Available | `Release` | only with no current order and not merged |
| Available | OutOfService / back | `SetOutOfService`, `ReturnToService` | `tables.manage` |
| Available | Occupied (companion) | `Merge`, `Join` (companion locked, `MergedIntoTableId`) | `tables.operate` |
| Occupied (companion) | Available | `Unmerge` | `tables.operate` |
| any live | Ordering / Preparing / Ready / Billing / Occupied | **derived from the active groups** by `TableOccupancy.Apply` (single writer, called through `TableOccupancyService.RecomputeAsync` from create, submit, request-bill, update, move, merge, kitchen ticket changes and chair release; before Phase 3 `FollowOrder`/`FollowKitchen` followed one pointer order, FLR-013) | order/ticket/bill/chair changes |

Derivation rule (Phase 3): most urgent across active groups, Ready > Billing > Preparing > Ordering > Occupied; no active group and no
occupied/awaiting-bill chair -> Available; OutOfService is preserved; GuestCount = sum of active groups; `CurrentOrderId` = oldest active
group (compat field that clients read). Phase 4 T2: a PaidSeated chair counts as in use (table stays Occupied); no group, nobody sitting and at least one Cleaning chair -> Cleaning.

Group -> table status (`GroupState.TableStatus`): Draft -> Ordering; any ticket Ready while the order is in the kitchen band (not Served), or order Ready -> Ready; BillRequested/Billed -> Billing; Submitted/Accepted/Preparing -> Preparing; Served -> Occupied. Paid, Completed and Cancelled orders are not groups. Pinned by `TableOccupancyTests` (Domain, 16 cases) and `Floor.TableOccupancyTests` (Application, 6 end-to-end).

## 7. Reservation (`ReservationStatus` 1-5) and waitlist

Booked=1, Seated=2, Cancelled=3, NoShow=4, AutoReleased=5. Every transition starts from Booked only.

| From | To | Method | Who |
|---|---|---|---|
| Booked | Seated | `Seat` | `reservations.manage` |
| Booked | Cancelled | `Cancel` (reason) | reservations.manage |
| Booked | NoShow | `MarkNoShow` | reservations.manage |
| Booked | AutoReleased | `AutoRelease` (grace elapsed) | system / reservations.manage |
| Seated / Cancelled / NoShow / AutoReleased | -- | terminal | |

Waitlist entry (flag `IsWaiting`, not an enum): waiting -> seated (`Seat`, assigns table) or cancelled (`Cancel`, idempotent); a non-waiting entry cannot be seated.

---

## Pinning

| Machine | Pinned by test | Status |
|---|---|---|
| Order | `TransitionMatrixTests.OrderTransitions_MatchTheDocumentedMatrix` (121 pairs) | pinned |
| Kitchen ticket | `TransitionMatrixTests.KitchenTransitions_MatchTheDocumentedMatrix` (36 pairs) | pinned |
| Table (order-derived part) | `TableOccupancyTests` (Domain), `Floor.TableOccupancyTests` (Application) | pinned by example |
| Table group | `TableGroupTests` (Domain, 19), `TableGroupCommandTests` (Application, 21) | pinned by example |
| Bill, Payment, CashShift, Chair, Reservation, Waitlist | existing behaviour tests in `Billing/BillTests`, `Cash/CashShiftTests`, `Floor/*` | documented from code; per-pair pinning deferred |

## Discrepancies found while documenting

- `OrderStateMachine` allows Billed -> Cancelled but `CanCancel` says Billed is NotCancellable; no API path reaches it (harmless, kept).
- Order `Close` (Paid -> Completed) has three callers: BillWorkflow (settle with no open ticket), CloseBill, KitchenSync (last ticket finishes after payment).
- The kitchen "Accepted" state is dead weight since Phase 3 Task 2: nothing moves to it, it stays for persisted rows (movable to Preparing, Ready, Cancelled; shown in the Preparing column from Task 5).

## 8. Table group (`TableGroupStatus` 1-2, added in Phase 5)

Active=1, Closed=2 (`Domain/Floor/TableGroup.cs`). Pinned by example in `tests/HotelPOS.Domain.Tests/Floor/TableGroupTests.cs` (19 cases).

| From | To | Method | When |
|---|---|---|---|
| (new) | Active | `TableGroup.Open(primary)` | first join; the primary must be active, not out of service, cleaning, billing, paid-and-seated or part of another group |
| Active | Active | `Join(table)` / `Remove(table)` | membership changes (rules in `10_MERGED_TABLE_WORKFLOW.md` section 2); a repeated join is a no-op |
| Active | Closed | `Close` | the party left (primary Available after the chairs of every table were released and cleaned) or the last companion was removed (BD-03) |
| Closed | -- | terminal | a table of a closed group may open a new group; the closed rows stay as history |

Membership rows (`TableGroupMembers`): open (`LeftAtUtc` null) -> left; a table has at most one open row (unique index). The group never changes `TableStatus`
by itself: `TableOccupancy` stays the single writer (a primary counts the chairs of its members; a member table keeps the status Occupied while joined).

## 9. Phase 8 changes (kitchen ticket; coded, UNTESTED - from `evidence/p8-notes.md`)
- **Ready -> Preparing (recall):** needs a reason; manager approval optional by setting `Kitchen.RecallNeedsApproval`; notifies the waiter and managers.
- **Ready -> Completed now has three authorisations (never payment, BD-04b):** waiter pickup (`WaiterPickup`: the order's waiter), manager (`ManagerOverride`), counter handover for non-dine-in (`CounterHandover`, new command). `POST orders/{id}/serve` follows the same pickup rule (`PickupPolicy`: owning waiter or Manager; never Admin, Cashier or Kitchen) and takes optional ticket ids; it is no longer open to Admin/Cashier.
- **Item amendments never change the ticket status** (`POST orders/{id}/items/{itemId}/amend`: Cancel, QtyReduce, NoteFix, ModifierFix). A ticket whose last open line is cancelled through amend follows the existing recompute (all lines cancelled -> Cancelled). A Ready ticket can have a line cancelled or reduced (stock written off, BD-21), but notes/options cannot change once Ready. Each amendment creates a `KitchenVoidTicket` (CANCEL or AMEND slip, number `-X1/-A1` per ticket) with `KitchenOrderAmendment` rows; New/Accepted lines are restocked, Preparing/Ready lines are written off.
- **Ready tickets not collected** re-ping the waiter + managers (+ cashiers for counter food) every `Kitchen.PickupReminderMinutes` (default 5) as `KitchenTicketUncollected`; this changes no state.
- **Ticket header** (`TableLabelAtCreate`, `ChairsLabelAtCreate`, `WaiterNameAtCreate`) is frozen at creation; a ticket whose order moved shows "now at T07".
- **Order item cancel with disposition (Phase 11, coded, untested):** a cancelled line's stock is restocked or written off by kitchen progress unless the request carries an explicit `Disposition`; a cancelled-after-cooking line writes a `PreparedCancelled` (7) ledger row.
- **No-kitchen lines (Phase 9, coded, untested):** a menu item with `RequiresPreparation = false` creates no ticket; an order with only such lines goes straight to Served so its bill can be requested.
