# 32 Implementation State

| Field | Value |
|---|---|
| Branch | `feature/enterprise-restaurant-pos-final` (from `main` 6e770eb; not pushed) |
| Last verified checkpoint | Phase 4 gate (2026-12-02): 2253 passed (evidence/p04-*). Phase 5 in progress: Tasks 1-3 committed (evidence/p05-task1..3-tests.txt) |
| Next action | `plans/P05_MERGED_TABLES.md` Task 4 (serving location, group-wide release). Tasks 1-3 done |
| Code changes so far | 2B T1–T6: payment filters; settle keeps live tickets; OrderBatchKeys; merge moves tickets; multi-group tables open no default order; unconfirmed sends: guarded draft slots (both clients), stored request replay + by-key lookup (Android), state-dependent 409s not replayed (API); Phase 3: transition matrix 07 pinned; Accept = Preparing; PickupKind + migration 38; TableOccupancy single writer; clients: no Start, Accepted shown as Preparing, pickup only Waiter/Manager |
| Migrations added | Phase37_OrderBatchKeys; Phase38_KitchenPickupKind; Phase39_ChairLifecycle (Chairs.IsActive, OrderChairs.HoldExpiresAtUtc/ReleaseReason, PaidSeated/Cleaning checks); Phase40_ReservationChairs (ReservationChairs + btree_gist exclusion); Phase40_OrderChairsRestrict (OrderChairs.ChairId FK Restrict); Phase41_TableGroups (TableGroups, TableGroupMembers, Orders.TableGroupId + backfill) - next free name: Phase41_<Topic> |
| Last full test run | 2253 passed / 0 failed / 2 skipped @ Phase 4 gate (`evidence/p04-*`) |
| Blockers | none for 2B–6. Hardware gates (devices, thermal printer, clean VM, multi-terminal Wi-Fi) remain NOT VERIFIED. |
| Owner questions pending | BD-10/11/15 (CA confirmation), BD-17 (Android cashier scope), installer/APK builds (Phase 21), JWT key rotation (SEC-010) |

## Log
- 2026-12-02 — Phase 0 baseline (build + tests green). Phase 1 audits by 5 parallel read-only reviewers; planner
  re-verified each P0 in source. Wrote 00, 03, 04, 30, 31, 32, 38, 39 and plans 2B/3/4/5/6.
- 2026-12-02 — 2B Task 1 done. Ruling: plan's `PaymentCounting.CountsTowardMoney` helper dropped (EF cannot translate a
  static method in a LINQ filter); filters use `Status != Voided` inline with comments — cost if wrong: none (same
  behaviour). Execution mode: owner asked to finish one task and ask before continuing, so no continuous run.
- 2026-12-02 — 2B Task 2 done. Rulings: (1) closing a Paid order moved into `KitchenSync.Recompute` via an optional
  `closeSettledOrder` flag (callers: KitchenTickets.ChangeCoreAsync, ServeOrder) instead of a new method — keeps the
  returned KitchenChange accurate for events; cost if wrong: another ticket-finishing path (e.g. a future handover
  command in Phase 8) must pass the flag. (2) Two existing tests encoded the bug (pay with uncooked food, expect
  order Completed / no pending tickets): `BillingTests.Refund_WithApproval_*` and `ReportTests.Dashboard_*` now cook
  and serve first; assertions unchanged. (3) Known follow-up: a Paid dine-in order with a live ticket still frees its
  chairs/table at payment — Phase 4 (PaidSeated) changes that.
- 2026-12-02 — 2B Task 3 done. Rulings: (1) key reused on a *different* order answers `DUPLICATE` (409) — the plan only
  said "conflict"; cost if wrong: a client that wrongly reuses a key sees an error instead of a silent replay.
  (2) `OrderBatchKey` is not a `BaseEntity` (key is the PK, no audit columns) and rows are never purged — one 40-byte row
  per append. (3) `KitchenOrders.MergedFromOrderId` added in this migration with the property but unused until Task 4.
  (4) Backfill SQL ran against empty tables in the test DB (syntax verified); not exercised with data — verify on a
  copy of a real DB in Phase 21 migration verification. (5) Lookup-by-key endpoint (`GET api/orders/by-key/{key}`) is
  built in Task 6 on top of OrderBatchKeys.
- 2026-12-02 — 2B Task 4 done. Rulings: (1) each source batch is shifted after the target's batches
  (offset = target.CurrentBatch) for both items and tickets, so grouping survives; the plan only said "keep batch".
  Ticket numbers (printed identity) are unchanged; `MergedFromOrderId` records the origin. (2) Cancelled source
  tickets stay with the cancelled source order; every other ticket (incl. Completed) moves. (3) Draft source or target
  → `ORDER_LOCKED` (refuse, not auto-submit). (4) `MergeOrders` still skips ownership/edit-lock/row-version checks
  (FLR-008) and has no preview (FLR-007) — Phases 4/5. (5) Only the API controller calls merge; no client UI does.
- 2026-12-02 — 2B Task 5 done. Rulings: (1) no new `ActiveOrders` DTO and no new server query: `TableDto.BillLetters`
  (already privacy-masked, covered by `TableBillLetterChairSeatingTests`) is the group list; `ActiveGroupCount` /
  `HasSeveralGroups` are computed on `TableDto` (serialised read-only like `AvailableBillLetters`). (2) `Table.CurrentOrderId`
  is NOT nulled for multi-group tables: Release/New-order buttons are keyed on it being null and would appear on a table
  with seated groups. (3) Android: no new group list — the existing ChairPicker is the chooser (own group opens
  `orders/{id}`); tables picker sheet routes multi-group tables to `tables/{id}`. (4) Desktop: group list in
  TableDetailsView, tile keeps BillLetters from the last map load only (realtime status events carry none).
  (5) Application-level `GetTable` test from the plan dropped (already covered by API tests above).
- 2026-12-02 — 2B Task 6 done. Rulings: (1) 409s that describe state "at that moment" (CONCURRENCY_CONFLICT,
  TABLE_NOT_AVAILABLE, ORDER_LOCKED, BILL_CLAIMED) are no longer stored by the idempotency middleware (the plan named only
  CONCURRENCY_CONFLICT); other 4xx are still replayed. (2) Android replays the stored request JSON verbatim with the same
  key instead of looking the key up first: the server is already idempotent for the same key (Orders.IdempotencyKey /
  OrderBatchKeys), so lookup is only used for IDEMPOTENCY_KEY_REUSED and for a leftover key with no stored request (a hold
  or an old draft). (3) While a send is unconfirmed the Android cart is locked (`Change` refuses) so the retry cannot
  differ from the stored request; cost if wrong: waiter cannot edit until the send resolves. (4) A held draft's key
  (RT-002) is still shared with Send — a leftover key is resolved by lookup and a found Draft order is reported as "already
  held"; separate hold/send keys remain Phase 6. (5) Guarded stores: `TrySaveAsync/TryRemoveAsync` (Android) and
  `TrySave/TryDelete` (desktop) refuse to touch a slot holding another screen's PendingKey; the plain Save/Remove stay for
  explicit discards. When refused, the screen warns once and does not persist (cost: that screen's cart is not saved until
  the other send resolves). (6) New endpoint `GET api/orders/by-key/{key}` is readable by every signed-in role like
  `GET api/orders/{id}` and applies GetOrder's waiter-ownership rule; added to the reviewed authorization-matrix.txt.
  (7) Desktop already cleared its key on rejections and replays an identical body (no bill letter/chairs on desktop), so
  only the slot guard was needed there.
- 2026-12-02 — 2B Task 7 (gate) done. Phase 2B complete: 13 register rows Fixed (the 6 P0s + KIT-002, ORD-002, ORD-004, ORD-005,
  RT-001, STK-003, RPT-001; FLR-007 part-fixed). 26 tests added, none removed. Open from 2B: Phase 37 backfill not exercised
  with real data; RT-002 (hold and send share a key) is Phase 6.
- 2026-12-02 — Phase 16 baseline task done (no production code changed; load tool + `run-profile.ps1` + 24 + 6 evidence runs).
  Result: normal/busy pace p95 ≤ 47 ms; flat-out ceiling ≈ 43 bills/s with `finalize` queueing from ≥ 30 clients (PERF-001, cause
  unproven). Tool bugs fixed on the way (guest count > seats; API ignores ASPNETCORE_URLS and bound 0.0.0.0:5000 for ~3 minutes
  with demo accounts — loopback-only now; scheduled backup wrote 2 files into C:\ProgramData\HotelPOS\Backups — deleted, no older
  backup touched, backups switched off in the harness). Owner should know about those two side effects.
- 2026-12-02 — Phase 3 Task 1 done (37ec154). 07 written from the code (9 machines); Order (121 pairs) and Kitchen ticket (36 pairs)
  pinned by `TransitionMatrixTests`. No production code changed. Found: `OrderStateMachine` allows Billed -> Cancelled but `CanCancel`
  rejects Billed, so no API path reaches it (documented, left). Bill/Payment/Cash/Chair/Table/Reservation are documented but only
  covered by existing behaviour tests, not pair-pinned (cost if wrong: a silent change there is not caught by the matrix test).
- 2026-12-02 — Phase 3 Task 2 done. `KitchenOrder.Accept` now = `Start` (New|Accepted -> Preparing; stamps AcceptedAt/By and StartedAt);
  `/accept` and `/start` are the same step for old clients. Rulings: (1) `New -> Accepted` removed from `KitchenOrderStateMachine`
  (nothing can produce a new Accepted ticket); `Accepted -> Ready` added so a persisted legacy Accepted row finishes; Accepted
  rows can still go Preparing/Ready/Cancelled; the deriver still maps an Accepted ticket to order Accepted — cost if wrong: none for
  new data, a row left Accepted shows as order "Accepted" until its ticket moves. (2) `AcceptKitchenTicketCommand` is idempotent when the
  ticket is already Preparing (was Accepted); on Ready it still answers InvalidState as before. (3) Tests whose premise was the two-step flow:
  Domain `Transitions_FollowTheTicketStateMachine` data (New->Accepted false, Accepted->Ready true); Domain
  `CloseOnSettle_LeavesNewAcceptedAndPreparingTicketsOpen(Accepted)` now builds a legacy Accepted row by reflection;
  Application `Workflow_RecordsTimestamps_*` StartedAt = accept time (the later /start is a no-op); Application
  `Cancellations_AndKitchenAverages_*` Accept no longer followed by a separate Start, prep average 23 instead of 20 (accept->ready; total 25
  and accept 2 unchanged); Api `StaffClientFlowTests` ticket is Preparing after /accept. Report "prep time" now measures accept -> ready.
- 2026-12-02 — Phase 3 Task 3 done. `PickupKind` enum (1 WaiterPickup, 2 CounterHandover, 3 SettledHandover, 4 ManagerOverride), nullable
  `KitchenOrder.PickupKind`, `Complete(..., kind = WaiterPickup)`, `HandOver` (Ready -> Completed, CounterHandover; command is Phase 8),
  `CloseOnSettle` records SettledHandover; DTO `KitchenTicketDto.PickupKind`; migration `Phase38_KitchenPickupKind` with the plan's backfill.
  Rulings: (1) column is `integer NULL` with a CHECK (NULL or 1-4), not smallint — every enum in this schema is stored as integer, one
  convention. (2) The plan's "waiter Picked-by-me query" did not exist (the Waiter role has no `kitchen.view`), so `GET api/kitchen/orders/completed`
  gained an optional `pickedByMe=true`: Completed tickets of the day with `PickupKind = WaiterPickup` and `CompletedBy` = the caller. Route
  and policy unchanged, so the authorization matrix is unchanged; nobody calls it yet (the waiter history screen is Phase 7/8 and needs a
  permission decision in Phase 12). (3) Bulk `ServeOrder` still records WaiterPickup whoever calls it (cashier included) — splitting that is Phase 8
  (BD-05). (4) KIT-004 marked part-fixed: HandoverCommand and the takeaway counter flow are Phase 8. Backfill SQL ran on an empty table only
  (syntax verified by MigrateAsync); verify on a copy of real data in Phase 21.
- 2026-12-02 — Phase 3 Task 4 done. `TableOccupancy.Apply` (Domain) is the only writer of `Table.Status/GuestCount/CurrentOrderId/OccupiedAt` for
  orders; `TableOccupancyService.RecomputeAsync(table, ct, keepSeated)` (Application, scoped) reads the table's active orders from the
  database plus unsaved changes of the unit of work and calls it. Callers migrated: CreateOrder, SubmitOrder, RequestBill, UpdateOrder,
  MoveOrder, MergeOrders, `ChairLifecycle.ReleaseOrderChairsAsync` (settle, void, cancel), `KitchenSync` (`Recompute` is now `RecomputeAsync`;
  6 callers). `Table.AttachOrder/AttachChairOrder/FollowOrder/FollowKitchen/DetachOrder/SetGuestCount` deleted; their guards live on as
  `Table.EnsureCanTakeNewOrder/EnsureCanTakeChairOrder`. `CurrentOrderId` stays (oldest active group) as the compat field the clients read.
  Rulings: (1) group status mapping keeps the old `Submitted -> Preparing` (the plan said "Submitted(no ticket) -> Ordering", but a
  GroupState has no ticket count and a sent order with no cooked item would flip existing behaviour); only Draft is Ordering. (2) A ticket
  counts as "any ready" only while the order is in the kitchen band and not Served (same as the old FollowKitchen). (3) `KitchenSync` does not
  touch the table when the order is no longer active (Paid with tickets still cooking): its party has left, and recomputing would free a table
  that was seated again. (4) "No active group" frees the table unless chairs are in use or `keepSeated` (cancel of an order opened on an
  already-seated table, as before); MergeOrders across two tables now leaves the source table Occupied while its chairs are still in use
  (old code freed it with chairs occupied; Phase 5 reworks cross-table merge). (5) Tests re-pointed to the new writer with the same
  assertions: Domain `Table_ShowsReady_WhileAnyTicketIsReady_AndOccupiedOnceServed` (KitchenTests) and
  `Table_FollowsTheOrder_AndCancellingRestoresWhatWasThereBefore` (OrderTests) now call `TableOccupancy.Apply` / `EnsureCanTakeNewOrder`
  instead of the deleted methods. (6) Cost: 2-3 extra small queries per table-changing command (orders, tickets, chairs of one table) — measure in
  Phase 16. Split-order children are not yet recomputed (SplitOrder never touched the table); the next recompute sums them.
- 2026-12-02 — Phase 3 Task 5 done. Shared Razor (Android) and desktop KDS: Accepted is no longer a column or a button state: `KitchenRules.ColumnOf(Accepted)`
  = Preparing with the single action Ready; the "Accepted" chip and the desktop "Start" button, `ShowStart` and `StartCommand` are removed;
  `AcceptCommand` always posts `/start` (same step as `/accept` on the server, works against old and new servers). `StatusPresentation` labels a
  legacy Accepted ticket "Preparing". Pickup is offered only to Waiter/Manager: Android `CanConfirmPickup` (role check on top of orders.create),
  desktop `TableDetailsViewModel(canConfirmPickup:)` fed from the session roles (Admin is not a pickup role on the server either). Rulings:
  (1) the Client board fixture `Board()` had a ticket accepted-in-the-New-column as its premise; T05 is now a plain New ticket (counts and
  orders unchanged) and its expected action is `accept` (was `start`); the legacy-Accepted case has its own new test. (2) Desktop admin
  read-only test lost its assertions on `ShowStart`/`StartCommand` because both members were removed (the button is gone; a reflection assertion
  in the new test pins that). (3) Existing "Waiter confirm pickup" desktop test unchanged: default `canConfirmPickup` = `canTakeOrders`.
  (4) Android has no separate source tree for these screens (shared Razor), so there is nothing else to change; not verified on a device.
- 2026-12-02 — Phase 3 Task 6 (gate) done. Phase 3 complete: build 0 errors; Domain 638, Application 378, Api 270, Client 306, Desktop 548 (+2 skipped) = 2140 passed, 0 failed
  (2B gate 1943, +197); evidence/p03-*. Issues: FLR-013 and KIT-009 Fixed, KIT-004 part-fixed (handover command is Phase 8). Open from Phase 3: Phase 37/38 backfills
  not exercised with data (Phase 21); desktop gate run 1 hit a WPF render-host hang (7 render rows, re-run clean); extra queries per table-changing command (measure in Phase 16);
  split-order children are not recomputed on split; no device check of the Android kitchen board.
- 2026-12-02 — Phase 4 Task 1 done (schema + settings). `Chair.IsActive`, `MarkPaidSeated`, `MarkClean`, `OrderChair.HoldExpiresAtUtc/ReleaseReason/SetHold/Release(now, reason)`,
  enums `ChairStatus.PaidSeated=6`, `TableStatus.Cleaning=8`, `ChairReleaseReason`, settings `Floor.*` (seeded, validated, shown under "Floor"), migration `Phase39_ChairLifecycle`
  with the FLR-003 orphan repair. Rulings: (1) `ReleaseReason` is `integer NULL` + CHECK, not smallint and the enum is a plain int — one convention for every enum
  here (as for PickupKind); cost if wrong: none. (2) The plan's "OrderChairs.ChairId FK Restrict" is **moved to Task 8** with the soft delete: Restrict now would make
  a table whose chairs ever had an order impossible to shrink (SyncChairs deletes chairs, cascade used to delete the history); cost if wrong: until Task 8 a capacity
  reduction still deletes allocation history (FLR-024 stays open). (3) `Chair.IsInUse` now includes PaidSeated (the guest still sits there: blocks capacity change,
  deactivation, joining, and counts as an occupied chair for the table); `Chair.Occupy` no longer accepts Cleaning (nothing could produce Cleaning before, so no behaviour
  change today); `MarkCleaning` is allowed from PaidSeated. (4) The four settings are seeded by `DbSeeder.SeedSettingsAsync` (adds missing keys at every start), not
  by the migration SQL; reads use code fallbacks equal to the defaults, so a database not yet re-seeded behaves as the defaults. (5) Cleaning icon "clock" (no new icon).
  Tests: Domain 650/650 (12 new), Application Floor+Settings 46/46 (5 new), Client status/primitives 100/100; solution build 0 errors.
- 2026-12-02 — Phase 4 Task 2 done (FLR-004). `ChairLifecycle.MarkPaidAsync/MarkDepartedAsync/MarkChairsCleanAsync`, commands `MarkGroupDepartedCommand`, `MarkChairsCleanCommand`, system command
  `ReleasePaidSeatedGroupsCommand` (+ `PaidSeatedReleaseService`), `TableOccupancy.Apply(..., cleaningChairCount)`, event `GroupDeparted`. Rulings: (1) "paid at" for the auto-departure is
  the last Settled bill of the order (`Bills.SettledAt`), so no new column; cost if wrong: a bill row deleted by hand would never auto-depart (the manual button still works).
  (2) `GroupDeparted` carries the order id but goes only to Admin/Manager/Cashier/Waiter, not to the kitchen and not to `All` (FLR-025 is about the table event, fixed in Task 8);
  cost if wrong: the Kitchen display does not learn of departures (it does not need them). (3) Mark departed is allowed only for Paid/Completed orders; an unpaid group must be
  cancelled or paid (cost if wrong: a waiter cannot free chairs of a group that walked out unpaid without the cancel flow). (4) A Cleaning table is not "Available": `Table.Occupy`/
  `CanTakeNewOrder` still need Available or Occupied, chair-level orders on the table remain allowed by `EnsureCanTakeChairOrder`. (5) Table guest count while a group sits paid =
  guests of the groups still being served (the paid group is no longer counted); table stays Occupied while any PaidSeated chair exists. (6) `ReleaseOrderChairsAsync` gained a
  `reason` (default Cancelled; settle in Payment mode passes Paid). (7) Existing tests changed (assertions follow the intended new behaviour): Application
  `Floor.TableOccupancyTests.SettlingGroupA_LeavesTableBusyWhileGroupBIsSeated` (chairs 1,2 PaidSeated instead of Free); Api `TableBillLetterChairSeatingTests` paying test (chairs 3,4
  PaidSeated, then `/departed` and Free so the shared demo table is left clean) and `TableChairOrderAcceptanceTests.Acceptance_ChairPartyFlow_*` (PaidSeated and label "A 3/4"
  after payment, `/departed`, then Free and "A 1/4"); `authorization-matrix.txt` +2 lines. Flake seen: the same acceptance test once failed waiting for chair event 3 (it waits for
  one SignalR signal then asserts two events); passed on two re-runs, not caused by this task.
- 2026-12-02 — Phase 4 Task 3 done (FLR-010, FLR-022). `IAppDbContext.LockTableAsync` (row lock on `Tables`, taken first in `CreateOrder` and `AssignOrderChairs` and again, harmlessly, in `ResolveAndOccupyAsync`),
  `AppErrors.ChairConflict`, `ErrorCodes.ChairConflict`, `ChairConflictDto`, `ChairDto.TableCode/Label`, `ChairLifecycle.ConflictAfterRaceAsync` (the unique-index fallback names the chairs too).
  Rulings: (1) a new error code `CHAIR_CONFLICT` instead of reusing `CONCURRENCY_CONFLICT`: both are 409; Android `ApiResult.IsChairConflict` keeps the cart exactly like `IsConflict` but toasts the
  server message; the desktop builder gets its handling in Task 4 (desktop orders have no chairs before it). Cost if wrong: an old client shows its generic 409 text. (2) The lock is a
  row lock on the table, not an advisory lock: it also queues table-status updates of that table made by the same commands, and cannot deadlock with the settle/depart/clean paths because they
  never wait on chair rows the seating transaction holds (disjoint chairs) and meet at the table row last. Settle/depart/clean do NOT lock first (a concurrent seating can still make one of
  them fail with the usual 409 row-version answer and be retried by the client). (3) `AppDbContext` implements the lock; the interface method is on `IAppDbContext` as the plan says (single implementer).
  (4) `ApiResult.IsConflict` is unchanged (CONCURRENCY_CONFLICT only); the page-level `RunAsync` conflict toast on Android therefore shows the server's chair message for a chair clash. Tests added only (no
  existing test changed except one added assertion in the Api bill-letter test). Pre-existing, NOT caused by this task: Client `Builder_ContinueOrder_PerItemDineInOrParcel_*` fails when run on its own
  (also at 27575b7, checked in a throw-away worktree); it passed in the Phase 3 full run, so it depends on test order or load.
- 2026-12-02 — Phase 4 Task 4 done (FLR-017/019/020 fixed, FLR-002 part-fixed). `ChairLifecycle.AllocateFreeChairs`, `ItemChairError`, reserved/cleaning rules in `ResolveAndOccupyAsync(..., reservationId)`, `SeatPartyCommand`
  (+ `POST api/tables/{id}/seat`), waitlist and chair-holding reservation seating delegate to it, `ErrorCodes.NotEnoughChairs`, Desktop `ChairPickViewModel` + picker on the new-order screen. Rulings: (1) `SeatParty` is
  CreateOrder without dishes (a nested command in the same transaction): an empty Draft order with chairs, owned by whoever seats. So a seated party shows table status **Ordering**, not Occupied; cost if wrong:
  hosts who seat reservations see Ordering and the group belongs to them until `TransferOrder`. (2) Table-level `OccupyTable` is NOT rewired (every table-level Occupy/Release/Merge flow and about 30 tests rest on
  "Occupied, no order, no chairs"): FLR-002 is therefore Part-fixed. Closed: chair-less orders (desktop) now hold chairs; waitlist and reservation seating allocate chairs. Still open: Occupy followed by an explicit chair
  lock on the same table can seat two parties on the same chairs. Cost if wrong: a double seating after a manual Occupy; remedy = point the clients Occupy at `/seat` (Phase 7/14 screens). (3) A reservation without
  chair numbers keeps the table-level seating (nothing to allocate); with chair numbers it seats the party on exactly those chairs and still needs the table Available. (4) A table with merged companions: a chair-less order
  takes min(guests, own free chairs) chairs, at least one (companion chairs cannot be allocated before Phase 5 task 3). (5) `CreateOrderRequest.ReservationId` is public contract but only meaningful to the seating
  flow; the server checks that each Reserved chair belongs to that very booking. (6) **For Task 6:** a SeatParty draft is exactly the "empty draft holding chairs" that the draft-hold expiry
  (BD-02, 20 min) would cancel; a seated walk-in who has not ordered yet is not abandoned, so the expiry must not apply to groups created by SeatParty (suggest: no `HoldExpiresAtUtc` for them, or clear it on touch).
  (7) Found and fixed: reopening a requested bill of an order with chairs always failed (AwaitingBill chair -> `Occupy()` refused); latent because no test had chairs there until chair-less orders got chairs.
  (8) Existing tests changed, each because a paid party now stays seated until departure (the chairs chair-less orders now hold are PaidSeated after payment): Application `BillingTests` x3 (split payment, without auto close,
  refund: `MarkGroupDepartedCommand` before the table-free assertion), `ReportTests.Dashboard_SummarisesTheDay_*` (depart before counting active tables), `ChairLifecycleTests.NewGroupCannotTakePaidSeatedChairs` (own Task 2
  test: the error code is now `CHAIR_CONFLICT`); Api `SplitBillApiTests`, `BillingApiTests`, `SeatGroupProductionApiTests` x2, `ReconciliationApiTests` (POST `/departed` before "table released"),
  `TableChairOrderAcceptanceTests` (waitlist seat now holds chairs on table D: the test cancels that group; the join test failed because of it), `FloorOverviewApiTests` (the free table must not be T03, which the test occupies: the stale map
  listed T03 as the first Available table once T01/T02 stayed seated), `authorization-matrix.txt` +1. Every other test passes unchanged.
- 2026-12-02 — Phase 4 Task 5 done (FLR-003, FLR-008, FLR-011 fixed on the server; FLR-016 part-fixed). `ChairLifecycle.ChangeChairsAsync`, `ChangeOrderChairsCommand` (+ `POST api/orders/{id}/chairs/change`), `OrderSteps.EditLockErrorAsync`,
  `MoveOrderCommand` rewritten, Split and Merge through `LoadForChangeAsync`. Rulings: (1) route `POST api/orders/{id}/chairs` stays `AssignChairs` (the Android client uses it); the new command is at `.../chairs/change`; cost if wrong:
  none (additive). (2) `MoveOrderRequest.RowVersion` is required (FLR-008 fix text); the only caller in the tests is updated; no client calls Move (API only), so nothing in production breaks; cost if wrong: an external script that moved orders
  without a version gets a validation error. (3) Same-table `MoveOrder` is refused, not redirected: the caller must say which chairs to add and release. (4) A move with no chairs named allocates free chairs on the target (it used to leave the group
  with none, FLR-002 again), and a target table that already has another group is now allowed for a move (it used to need an empty table when no chairs were named). (5) Reason `Left` lowers the order guest count by the chairs
  released; `Moved` leaves it. Cost if wrong: guests of a party that shares a chair keep their count wrong until edited by hand. (6) Only `Left` sends a released chair to Cleaning (when `Floor.CleaningRequired`); a chair given
  up by a party that stays (`Moved`) is Free at once. (7) Release the chairs of a group that is paying is not part of this command (that is `/departed`, Task 2). (8) FLR-016 is only part-fixed: a move frees the old table companions; moving a **merged** group (the
  group moves its table group, or closes it with confirmation) is Phase 5. (9) Not done in this task (plan lists none): the Android "Release chair" button and desktop client calls of `/chairs/change`; FLR-011 is fixed for the server and API only.
  Existing test changed: Api `SeatingLabelDocumentsTests` move request carries `RowVersion`; `authorization-matrix.txt` +1 line.
- 2026-12-02 — Phase 4 Task 6 done (FLR-012 fixed). `ChairLifecycle.RefreshDraftHoldAsync/ReacquireChairsAsync`, `ExpireDraftHoldsCommand` + `DraftHoldExpiryService` (60 s), audit `Order.DraftHoldExpired`, `CreateOrderCommand.SeatedParty`.
  Rulings: (1) hold minutes = 20 (BD-02), not the 10 in the FLR-012 text. (2) Who holds: the Android lock draft (empty, made by CreateOrder) from creation; any draft once it has dishes or already held; a `SeatParty` draft (carry-over from Task 4) has NO hold until its first dish
  is saved, so a seated walk-in is never "abandoned". Cost if wrong: a seated party whose host clears the cart after adding dishes is then treated as an abandoned lock and cancelled after 20 min idle. (3) An expired empty draft is cancelled in the owning waiter's name
  (`Order.Cancel` needs a user id; a system user does not exist), reason "Draft hold expired..."; the audit row says `Automatic = true`. (4) A draft with dishes keeps its order (still Draft, table shows Ordering) but gives up chairs and bill letter; sending it takes chairs again (same chairs if
  free, else lowest free, count kept, else `NOT_ENOUGH_CHAIRS`) and a new letter; an old chair-less draft is sent as before. (5) Hold refresh is on create, items replace, details update, add chairs, change chairs, move, send (clears). Other draft-touching paths (hold/lock endpoints
  that do not change the order) do not refresh; a draft the waiter only opens does not extend its hold. No existing test changed.
- 2026-12-02 — Phase 4 Task 7 done (FLR-018 part-fixed). `ReservationChair` entity, `ReservationChairRows` (capacity, clash, sync, status follow), migration `Phase40_ReservationChairs`. Rulings: (1) exclusion constraint written in the migration SQL only (not `HasExclusionConstraint`) so it
  can carry a name the code can recognise; cost if wrong: a model snapshot diff never shows it. (2) The old `ReservationOverlap.HasOverlapAsync` check stays as a second guard for legacy rows that the backfill skipped; the new check runs first because it names chairs. (3) A booking with no chair numbers holds every ACTIVE chair of
  its table (rows created at booking time): a chair added to the table later is not held by it; cost if wrong: such a chair can be double booked until the booking is edited. (4) Party-size rule: party > chairs chosen, or party > table seats; the plan said only "capacity check vs party size". (5) `ReservationChairs.ChairId` FK is Cascade
  (Task 8 soft delete means a chair row is never deleted by capacity changes anyway). (6) Not done from the FLR-018 fix text: a hold job that marks chairs Reserved when the booking window opens (the Reserved flag is still set only at booking time inside the soon window, and
  `ReleaseReservedChairsAsync` keeps another booking's current holds), and `ReservationTables` (multi-table bookings): left open in 03. (7) Existing test changed: `ReservationTests.UpdateReservation_WithValidFields_UpdatesAndPublishes` party 5 -> 4 (table of 4).
- 2026-12-02 — Phase 4 Task 8 done (FLR-024, FLR-025 fixed). `Chair.Deactivate/Reactivate`, `Table.SyncChairs` switches seats off/on, migration `Phase40_OrderChairsRestrict`, `TableEvents.PublishStatusAsync` broadcasts no order identity, desktop tile `NeedsIdentity/ApplyIdentity`.
  Rulings: (1) the plan's second migration also uses the `Phase40_` prefix as the owner's instruction for this run said (two migrations share it; the timestamp orders them). (2) The FK became Restrict and is not "ON DELETE SET NULL"; `OrderItems.ChairId` keeps its existing SET NULL. (3) A capacity cut is also refused while a Booked reservation holds the seats, otherwise a
  booking would point at a switched-off chair; cost if wrong: an admin must cancel the booking first. (4) `OrderId/OrderNumber` stay in the event contract as always-null fields rather than being removed (older clients still deserialise); cost if wrong: none. (5) Desktop: the map no longer learns the order from the event; `NeedsIdentity` (seated, not Occupied, no order known) triggers one
  `GET api/tables/{id}`; the plain "Occupied" status has no order by definition. Android needed no change (refreshes on any event). Release/Departed buttons: Task 9.
- 2026-12-02 — Phase 4 Task 9 done (TC3, UX9; FLR-011 closed on the clients). See 28 for the surface. Rulings: (1) "Release a chair" on Android is an action sheet listing the group's own chairs, not a chair tap: a tap on a chair already means "select / open the group" and
  must not also release. Desktop has a Release button on the group's own chips. Reason is always `Left` (guest got up); changing seats (`Moved`) has no UI yet. (2) Mark departed is offered only when the viewer is the group's waiter or a manager (the server enforces the same, 403 otherwise); on
  Desktop an unknown user id (tests) does not gate by owner. (3) Mark chairs clean: all Cleaning chairs of the table at once. (4) Tapping another waiter's occupied chair gives a toast ("Occupied — Bill B"), never the group (Phase 2B masking); a manager or cashier gets the order id from the server and opens it. (5) The chair
  summary text and tap routing live in Contracts (static, not serialised) so both clients and their tests share one rule. (6) FLR-002 remainder (desktop keypad Occupy on a chaired table) recorded in 03, not fixed: no Phase 4 task covers it and about 30 tests rest on a chair-less Occupy. (7) Flaky tests
  fixed (not just noted): see 33. (8) Not looked at on a real screen: XAML is only covered by the render test (`ScreenRenderingTests`, green) and view-model tests; no screenshot or device check. NOT VERIFIED visually.
- 2026-12-02 — Phase 4 Task 10 (gate) done. Phase 4 complete: build 0 errors; Domain 661, Application 441, Api 270, Client 319, Desktop 562 (+2 skipped) = 2253 passed, 0 failed (Phase 3 gate 2140, +113); evidence/p04-*. Issues: FLR-003/004/008/010/011/012/017/019/020/022/024/025 Fixed; FLR-002, FLR-016, FLR-018 Part-fixed (remainders in 03).
  Existing tests changed in Tasks 6-9: `ReservationTests.UpdateReservation_WithValidFields_UpdatesAndPublishes` (party 5 -> 4, table of 4 seats); the two flaky tests were made deterministic (`Acceptance_ChairPartyFlow_*` wait loop, `Builder_ContinueOrder_PerItemDineInOrParcel_*` WaitForAssertion); nothing else.
  Open from Phase 4 (carry-over): (1) FLR-002 remainder: desktop keypad Occupy on a chaired table; (2) FLR-018: hold job that marks chairs Reserved when the window opens, multi-table bookings; (3) Phase 37-40 backfill SQL (OrderBatchKeys, PickupKind, Phase39 orphan-chair repair, Phase40 ReservationChairs backfill + `btree_gist`
  extension creation) have only run on empty tables and the extension needs a database role that may create trusted extensions: **verify all of it on a copy of a real database in Phase 21**, and add `btree_gist` to the installer/ops prerequisites; (4) no device, screenshot or real-screen check of the new floor UI (render test and view-model/bUnit tests only);
  (5) the three Domain tests for chair soft delete were written after the code (not red first); (6) the unused `orderNumber` parameter of `TableEvents.PublishStatusAsync` can be removed in a later clean-up; (7) Android has no UI for "Moved" seat changes (server supports it).
- 2026-12-02 — Phase 5 Task 1 done (FLR-014 fixed; FLR-015, FLR-023 started). `TableGroup`/`TableGroupMember`, `Order.TableGroupId`, `TableGroups` (Application service), `TableGroupBackfill`, migration `Phase41_TableGroups`, error codes `TABLE_HAS_OTHER_GUESTS`, `TABLE_GROUP_HAS_SEPARATE_ORDER`, `TABLE_RESERVED_SOON`. Rulings: (1) the migration is named `Phase41_TableGroups` (the plan said Phase40; the owner's instruction for this run: Phase40 names are taken); the plan's other columns are added by the task that needs them (serving table in T4, consolidations in T5, share lines in T7), each as its own `Phase41_<Topic>` migration, so no applied migration is ever edited. (2) `Table.Merge`/`Table.Join` are deleted (plan: delete the duplicate domain methods); the legacy routes now call `TableGroups.JoinAsync` already in Task 1 because the old methods no longer exist (Task 2 adds the new command names, adapters rules and the realtime event). (3) The "reserved soon" window is the existing constant `ReservationLimits.ReservedSoonWindowMinutes` (60); the plan's setting `Reservations.HoldWindowMinutes` does not exist (cost if wrong: the window is not configurable). (4) A primary with two or more active orders (bill letters A and B) cannot take companions: `TABLE_GROUP_HAS_SEPARATE_ORDER`, "combine them first" (a group has exactly one shared order). (5) The primary shows `Occupied` with no order is fine: a group may exist before its order (merge after Occupy); `PrimaryOrderId` is attached when the order is created (Task 3). (6) The FLR-006 "active join" skip in `RecomputeAndFreeCompanionsAsync` is removed now, not in Task 4: with groups written for every merge it would have stopped every group from ending; consequence: a group is closed (companions freed) as soon as the primary table becomes Available, which also makes `unjoin` after a cancel a no-op success (existing test `Acceptance_JoinAndUnjoinTables_...` unchanged and green). (7) The two-terminal race (FLR-014) is decided by the unique index, tested with two contexts that both read the table as free; the command-level lock of all involved tables in id order is added with the command in Task 2. Not exercised with real data: backfill SQL (Phase 21).
- 2026-12-02 — Phase 5 Task 2 done (FLR-015, FLR-021 fixed). `JoinTablesToGroupCommand`, `RemoveTableFromGroupCommand`, legacy merge/join/unmerge/unjoin as adapters (nested `ISender`, one transaction), `TableGroupChanged`. Rulings: (1) the plan's `tables.override` permission does not exist and adding a permission touches the role map, the roles screen and the Phase 12 matrix, so the override needs the existing manager permission `tables.manage` (Waiter and Cashier do not hold it). Cost if wrong: Phase 12 may want a separate permission; the check is one line. (2) The new commands have no HTTP route of their own: the old routes call them, `JoinTablesRequest` gained `OverrideReservation`; cost if wrong: a client wanting a different shape of body needs a route (then an authorization-matrix line). (3) `TableGroupChanged` never carries the shared order id (same reasoning as FLR-025), although the plan lists `PrimaryOrderId`; the field exists and is null. (4) Join is idempotent, legacy merge is not (existing test `MergeRules_Refuse...` expects an error for the repeat): the error is kept in the merge adapter only. (5) A primary table with two or more bills is refused with `TABLE_GROUP_HAS_SEPARATE_ORDER`, a companion with its own order too; both point at "Combine orders" (Task 5). (6) Table rows are locked in id order for the join and the remove; seating (Task 3) locks only the primary, so the two cannot deadlock. (7) `TableMerges.ReleaseCompanionsAsync` keeps its name and callers (settle, cancel, void, depart, move) and now closes the group, frees the companions and raises `TableGroupChanged{Active=false}`. Not verified: the group event in a running client (clients subscribe in Task 6).
- 2026-12-02 — Phase 5 Task 3 done (FLR-005 fixed). `ChairLifecycle.ResolveAndOccupyAsync` takes `chairRefs` and resolves in the group, `AllocateGroupChairs`, per-table chair events (`QueueChairEventsAsync`), `CreateOrder`/`AssignOrderChairs` group rules, `GetTable`/`GetTableMap` member order, `TableOccupancyService` counts companion chairs, Android `ChairPicker.Companions`, Desktop chair chips. Rulings: (1) the plan says `ChairNumbers` is valid only when the group has one table; the existing acceptance test `Acceptance_JoinAndUnjoinTables_...` creates an order on a joined primary with `ChairNumbers`, so bare numbers keep meaning the order own table (cost if wrong: a client sending 3 for "T02 chair 3" seats T01 chair 3; the field is documented and every group-aware client sends ids or refs). (2) `ChairRef` is a sealed record (class), not a record struct: it is a JSON body type. (3) A chair-less party on a group needs a free chair per guest across the group (the Phase 4 tolerance "at least one chair" for merged tables is gone); cost: a group with a taken chair on the primary refuses a party that exactly fills the capacity (409 `NOT_ENOUGH_CHAIRS`, the waiter picks chairs). (4) A group has one party order: a second order on the primary of a group (also a chair lock with a new bill letter) is refused while the party order is active or paid-but-seated; a Cancelled party order is replaced by the next. Splitting a bill is the way to several bills, not several orders (cost if wrong: a venue that seats two parties at joined tables must unjoin first). (5) Only the primary table is row-locked for seating (no deadlock with join/remove, which lock in id order). (6) The Android order builder page still shows only the primary table chairs: tagging a dish to a companion chair is not offered (open, listed in 03/39); chair locks from the table details page work across tables. (7) The desktop keeps no per-table chair event routing for companions beyond what the map already does (companion tiles follow their own events); not verified in a live run. (8) Existing test changed: Api `SeatGroupProductionApiTests.Unmerge_KeepsTheOrderAndItsHistory_ButNotWhenGuestsWouldNotFit` now releases the guests on the companion chairs (chairs/change, reason Left) before the unmerge that used to succeed right after lowering the guest count; all its other assertions are unchanged (a six-guest party now holds chairs on both tables, MT8 refuses taking a table from seated guests). (9) RED for the Application and Api Task 3 tests was not run separately (they did not compile before: `ChairRef`, `ChairRefs`, `ChairLabels`); the Client and Desktop tests were seen failing first.
