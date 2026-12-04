# 09 — Table / Chair / Group / Merge / Reservation Audit (read-only source audit, 2026-12-02)

Branch `feature/enterprise-restaurant-pos-final` @ 6e770eb. Paths are relative to `Restaurant_Pos/src` unless prefixed `tests/`. No build or test run was done; every finding comes from reading the source. Claims in `.chatgpt/desktop-android-transformation/10_BUSINESS_FLOW_VERIFICATION.md` §6 ("AUTOMATED TEST VERIFIED") cover the happy paths only. None of the defects below is exercised by those tests.
how
> **Phase 4 status (2026-12-02):** FLR-003, 004, 008, 010, 011, 012, 017, 019, 020, 022, 024, 025 fixed; FLR-002 and FLR-018 part-fixed; FLR-016 part-fixed (merged-group move is Phase 5); FLR-001 was fixed in 2B. Details and remainders: 03 and 32. The findings below describe the code as audited, before Phase 4.
> **Phase 5 status (2026-12-02):** FLR-005, 006, 009, 014, 015, 016, 021 fixed (FLR-007 completed with the consolidation preview); FLR-023 part-fixed (backfill SQL idempotent and tested on seeded rows, not on real data). The final rules are in `10_MERGED_TABLE_WORKFLOW.md`.

---

## (a) Current implementation

### Entities
| Entity | Key fields | File |
|---|---|---|
| `Table` | `Code` (unique), `Capacity`, `Status` (TableStatus), **`CurrentOrderId`** (single pointer, FK Restrict), `GuestCount`, `OccupiedAt`, **`MergedIntoTableId`** (self-FK; companion → primary), `MergedTables`, `Chairs`, xmin `RowVersion` | Domain/Floor/Table.cs:22-46, 86-89 |
| `Chair` | `TableId`, `Number` (unique per table), `Status` (ChairStatus), xmin `RowVersion`. No order pointer. | Domain/Floor/Chair.cs:25-30; Infrastructure/.../FloorConfigurations.cs:62-74 |
| `OrderChair` (the allocation) | `OrderId`, `ChairId`, `IsActive`, `AssignedAtUtc`, `ReleasedAtUtc`. FK cascade to Chairs and Orders | Domain/Orders/OrderChair.cs:31-37; OrderConfigurations.cs:103-116 |
| `Order` (= one customer group / bill) | `TableId`, **`BillLetter`** (A..Z, limited to table capacity), `WaiterId`, `GuestCount`, `OpenedOnOccupiedTable`, edit-lock fields, `OrderChairs` | Domain/Orders/Order.cs:54-91 |
| `OrderItem` | legacy `SeatCode` ("01A", validated against the table and its merged tables), **`ChairId`** (nullable, indexed, **no FK, not validated**) | Domain/Orders/OrderItem.cs:49-64; OrderConfigurations.cs:78-80 |
| `TableJoin` | `PrimaryTableId`, `ParentOrderId`, `TableIdsCsv` (string), `IsActive`, `JoinedAtUtc/UnjoinedAtUtc`. No FKs, non-unique index (PrimaryTableId, IsActive) | Domain/Floor/TableJoin.cs:7-53; FloorConfigurations.cs:76-84; Migration Phase34:98-118 |
| `Reservation` | single `TableId`, `PartySize`, `Start/EndTimeUtc`, `ChairNumbersCsv`, Status Booked/Seated/Cancelled/NoShow/AutoReleased | Domain/Floor/Reservation.cs:30-43 |
| `WaitlistEntry` | `GuestCount`, `IsWaiting`, `AssignedTableId` (bookkeeping only) | Domain/Floor/WaitlistEntry.cs:40-47 |

### Statuses
- `TableStatus` Available/Occupied/Ordering/Preparing/Ready/Billing/OutOfService. There is no Cleaning status. Table status follows **one** order through `FollowOrder`/`FollowKitchen` (Table.cs:360-383).
- `ChairStatus` Free/Occupied/AwaitingBill/Cleaning/Reserved. `Chair.MarkCleaning` (Chair.cs:58) has **no caller**. `Chair.Occupy` accepts Free, Reserved or Cleaning (Chair.cs:40-44). `Chair.Release` sets Free unconditionally (Chair.cs:78).

### How a seat group is represented
Group = one `Order` with a `BillLetter` plus active `OrderChairs` rows. Android "Lock chairs" builds a `CreateTableOrderRequest{BillLetter, ChairIds, ChairNumbers, Submit=false}` (Client.Shared/Pages/Waiter/TableDetailsPage.razor:493-525). The server picks the next free letter if none is given (CreateOrder.cs:147-158). `Table.CurrentOrderId` points at the first group. Later groups attach through `AttachChairOrder` without changing the pointer (Table.cs:339-358).

### Transitions (chair)
- Free/Reserved/Cleaning → Occupied: `ChairLifecycle.ResolveAndOccupyAsync`, called by CreateOrder, AssignOrderChairs and MoveOrder (ChairLifecycle.cs:28-120).
- Occupied → AwaitingBill: RequestBill (ChairLifecycle.cs:122-143). AwaitingBill → Occupied: ReopenBill (145-166).
- → Free plus link deactivated: settle (BillWorkflow.cs:211), cancel order (CancelOrder.cs:125), void bill (VoidBill.cs:139), and MoveOrder's in-place release (MoveOrder.cs:96-104).
- Free → Reserved: only when a reservation is created or updated **inside** the "reserved soon" window (ChairReservationSync.cs:44-72). Reserved → Free: on seat, cancel or no-show (74-97), and by the 30 s auto-release service (99-176; Api/Hosting/ReservationAutoReleaseService.cs:9).

### Table pointers and merges
- `Table.CurrentOrderId`: the first active order. After that order is paid it is re-pointed to the next active order (ChairLifecycle.cs:198-213).
- Two merge mechanisms write the **same** `MergedIntoTableId` column:
  - `MergeTablesCommand` (`POST api/tables/{id}/merge`): used by both clients. The primary must already be seated. Writes no TableJoin row (MergeTables.cs:47-79; Table.cs:95-123).
  - `JoinTablesCommand` (`POST api/tables/join`): API only, no client calls it. The primary may be Available. Adds a `TableJoin` row (JoinTables.cs:49-131; Table.cs:126-154).
- `MergeOrdersCommand` (`POST api/orders/merge`), `MoveOrderCommand` (`/move`) and `SplitOrderCommand` (`/split`) are API only. No desktop or Android caller exists (grep of Client.Shared and Desktop).

### DB constraints that exist
- `IX_OrderChairs_ChairId_Active`: UNIQUE(ChairId) WHERE IsActive (OrderConfigurations.cs:110; Phase34:199-204). **This is the real double-allocation guard.**
- `IX_Orders_TableId_BillLetter_Active`: UNIQUE(TableId, BillLetter) WHERE active (OrderConfigurations.cs:40-43; Phase35:98-100).
- `IX_Chairs_TableId_Number` unique. xmin row versions on Table, Chair, Order and Reservation. Check constraints on statuses and capacity.
- Every command runs in one transaction (Application/Common/Behaviors/TransactionBehavior.cs:32). `DbUpdateConcurrencyException` and unique violations become HTTP 409 (Api/Common/ExceptionHandlingMiddleware.cs:30-41).
- **Missing**: membership of the chair's table in the order's table or table group, a reservation overlap exclusion constraint, uniqueness of TableJoin membership, an FK on `OrderItem.ChairId`, and a "member table cannot itself be primary" rule (only the domain checks it).

### Real-time events
`TableStatusChanged` (audience All; carries `CurrentOrderId`/number) (TableEvents.cs:20-35). `ChairStatusChanged`, one per chair with no order data (37-69). `TableJoined`, raised only by Join/Unjoin (71-84). Order events `Moved`/`Merged`/`Split` (MoveOrder.cs:190, MergeOrders.cs:164, SplitOrder end). MergeTables raises only `TableStatusChanged`.

### Clients
- **Android** (Client.Shared): `ChairPicker.razor` handles bill-letter selection, multi-chair lock, opening your own or a privileged-visible group's order from a chair, and privacy masking. It shows **only the opened table's chairs** (ChairPicker.razor:190-199; TableDetailsPage.razor:113).
- **Desktop WPF**: no chair picker and no bill-letter UI. The table details screen shows only `Table.CurrentOrderId` (Desktop/Modules/Tables/TableDetailsViewModel.cs:207-209, 266-276). Desktop orders are created without chairs.

---

## (b) Requirement coverage

| # | Requirement | Verdict | Evidence |
|---|---|---|---|
| 1a | Several independent groups per table (own order, bill, KOT, waiter, payment) | **Implemented (Android/API)**, **Missing (desktop)** | CreateOrder.cs:140-159, 227-243; desktop shows one order (TableDetailsViewModel.cs:269) |
| 1b | Occupied chairs not selectable for a new group | **Partial**: guarded only for chairs with an active `OrderChair`. Chair-less occupancy (desktop orders, Occupy, SeatReservation) leaves chairs Free → FLR-002 | ChairLifecycle.cs:74-103 |
| 1c | Occupied chair opens that group's order; never an unrelated order | **Partial**: the chair click is correct (TableDetailsPage.razor:550-556), but opening the *table* loads `CurrentOrderId` (group A) → FLR-001 | TableDetailsPage.razor:687-691 |
| 1d | Chair identity = physical chair ID | **Partial**: `ChairIds` accepted, but `ChairNumbers` are resolved per table. Labels are "C1" with no table qualifier | ChairLifecycle.cs:47-71; ChairPicker.razor:240 |
| 2 | Concurrent allocation blocked at DB level; reject, keep cart, name the chair | **Implemented (DB)** through the partial unique index and Chair xmin. **Partial (UX)**: the DB-level message does not name the chair (FLR-022), and different-chair seats get a false conflict (FLR-010) | OrderConfigurations.cs:110; CreateOrder.cs:260-277 |
| 3a | Paying bill A releases only A's chairs; B and C untouched | **Implemented** | ChairLifecycle.cs:168-213 |
| 3b | Table not free while others remain; accurate counts | **Partial**: stays occupied, but `GuestCount` goes stale when a non-pointer group pays (FLR-013) | ChairLifecycle.cs:198-213 |
| 3c | Payment vs physical departure; cleaning | **Missing** (FLR-004) | BillWorkflow.cs:211; Chair.cs:58 has no caller |
| 4 | Join existing group / add chairs | **Implemented** (AssignOrderChairs, Android) | AssignOrderChairs.cs:79 |
| 4 | Change chair / one customer leaves early | **Missing/Wrong**: no release command; MoveOrder on the same table corrupts data (FLR-003, FLR-011) | |
| 4 | Move group to another table | **Partial**: API only; companions left behind (FLR-016) | MoveOrder.cs |
| 4 | Separate bills | **Implemented** | |
| 4 | Combined bill for several groups | **Wrong**: only MergeOrders, which breaks KOTs and skips ownership checks (FLR-007/008) | |
| 4 | Leave without ordering | **Partial**: the empty draft must be cancelled by hand; no expiry (FLR-012) | |
| 4 | Pay but stay seated / cleaning | **Missing** (FLR-004) | |
| 4 | Out of service | **Implemented** (table only; Join/Merge/Create reject OOS) | Table.cs:293-311 |
| 4 | Reservation arrives while seated | **Wrong**: Seat requires the whole table Available; seating allocates no chairs (FLR-002, FLR-018) | SeatReservation.cs:80-90 |
| 4 | Held order blocking chair; abandoned draft or expired lock recovery | **Missing** (FLR-012) | |
| 5a | Joined tables stay separate with own number/capacity, joined indicator, primary ref | **Implemented** (MergedIntoTableId, chips, overview zeroes companions) | GetTableOrderOverview.cs:106-144 |
| 5b | ONE primary order; opening either table leads to it; no second order on T02 | **Implemented** for a single group (companion blocked: CreateOrder.cs:142, Table.cs:83; Android "Open primary"). Opening the primary with several groups → FLR-001 | |
| 5c | Chair resolution across the join group (T01-C1 vs T02-C1) | **Missing**: confirmed scoped to one TableId (FLR-005) | ChairLifecycle.cs:41-44 |
| 5d | Per-item serving location across joined tables on one KOT | **Partial**: legacy `SeatCode` spans merged tables (OrderItemFactory.cs:45-48, 97); physical `ChairId` is unvalidated (FLR-020) | |
| 5e | Settlement releases both tables | **Implemented for MergeTables** (TableMerges.cs:25-41). **Wrong for JoinTables** (FLR-006) | ChairLifecycle.cs:214-221 |
| 5f | No double counting | **Implemented** in overview and map (companion = 0 guests/value) | GetTableOrderOverview.cs:127-144 |
| 6 | Merge empty tables | **Partial**: Join (API) allows it, Merge (clients) refuses (Table.cs:102) | |
| 6 | Add empty table to occupied group | **Implemented** | |
| 6 | Unrelated occupied / reserved / OOS / duplicate / nested target | occupied, OOS, duplicate, nested: **Implemented** (Table.cs:107-111, 138-142). Reserved: **Missing** (FLR-021) | |
| 6 | Simultaneous / cyclic merge from two terminals | **Wrong**: race can create a cycle (FLR-014) | |
| 6 | Explicit consolidation with preview; keep KOT refs; no 2nd stock deduction; no re-fire | **Wrong** (FLR-007) | MergeOrders.cs:93-119 |
| 6 | Unmerge only when safe | **Partial**: checks legacy SeatCodes and the pointer order only (MergeTables.cs:120-137). Join's unjoin checks orders but treats Paid as open (JoinTables.cs:183-191) | |
| 7 | Single source of merge rules | **Wrong**: three overlapping workflows (FLR-015) | |
| 8 | Reservations: early/late/no-show/expiry/cancel | **Partial**: commands exist and auto-release runs; chair holds are inconsistent (FLR-018) | |
| 8 | Larger party needing joined tables | **Missing** (one TableId per reservation) | Reservation.cs:30 |
| 8 | Waitlist promotion | **Missing** (FLR-019) | WaitlistHandlers.cs:143-171 |
| 8 | Never promise unavailable seats; no conflict with real allocation | **Wrong**: no capacity check, race-prone overlap check, server lets walk-ins take Reserved chairs (FLR-017/018) | |

---

## (c) Issues

Severity counts: **P0 1 · P1 8 · P2 12 · P3 4** (25).

### FLR-001: Opening a multi-group table shows group A's order as "the table's order" (wrong customer)
- **Severity**: P0
- **Evidence**: Android TableDetailsPage.razor:687-691 loads `_detail.Table.CurrentOrderId` when no order is given. GetTable.cs:150-158 nulls `CurrentOrder` for non-owners but keeps `Table.CurrentOrderId` in the TableDto, unlike GetTableMap.cs:161-164. Desktop TableDetailsViewModel.cs:266-276 always shows `CurrentOrderId`, and `ShowRequestBill`/`ShowCancelOrder` act on it. Desktop has no route to groups B and C.
- **Repro**: T01 has A (chairs 1-2), B (3) and C (4). A cashier on desktop clicks T01 to bill B, sees order A with "Request bill", and bills or cancels A. On Android, a captain or a waiter with AllowAnyWaiterToEditOrders opens T01 and the Details tab shows A with Add items, Cancel and Request bill.
- **Root cause**: the table-level single `CurrentOrderId` pointer is still used as the table's order after multi-group seating was added.
- **Fix**: when a table has more than one active group, the table screen must show a group list (letter, chairs, waiter, status) and never auto-select. Remove the auto-load at TableDetailsPage.razor:687 when `BillLetters.Count(occupied) > 1`. Add `ActiveGroups` (orderId, letter, chairs, waiter, status; privacy-masked) to `TableDetailDto` and `TableDto`. Desktop: add a group list plus a chair picker to TableDetailsView, and bind every order action to the selected group. Strip `CurrentOrderId` for non-owners in GetTable as GetTableMap does.
- **Verification**: Api.Tests `TableDetail_WithThreeGroups_ReturnsGroupList_AndNoImplicitCurrentOrder`; Client.Tests `TableDetails_MultiGroupTable_DoesNotAutoOpenFirstGroup`; Desktop.Tests `TableDetailsViewModel_MultiGroup_RequiresGroupSelectionBeforeBillOrCancel`.

### FLR-002: Occupancy without chair allocation lets a second group take physically occupied chairs
- **Severity**: P1
- **Evidence**: The CreateOrder chair path (CreateOrder.cs:140-159) never checks chair-less active orders. Desktop creates orders with no chairs (no ChairIds anywhere in Desktop). `OccupyTable` → `Table.Occupy` (OccupyTable.cs:56) marks no chairs. `SeatReservation` releases the reserved chairs to Free and then does a table-level `Occupy` (SeatReservation.cs:86-90). ChairPicker offers every Free chair (TableDetailsPage.razor:124).
- **Repro**: (a) Desktop opens order #10 on T01 for 4 guests, no chairs. An Android waiter opens T01, sees 4 Free chairs, locks chairs 1-2 as Bill B. Result: two groups on the same seats. (b) Seat reservation "Kumar, 4" on T01. Its chairs become Free and a walk-in locks them.
- **Root cause**: two occupancy models coexist (table-level GuestCount vs chair-level OrderChairs) and the chair path ignores the table-level one.
- **Fix**: (1) Rule: a dine-in order on a table that has Chairs rows must own ≥1 chair. CreateOrder without chairs auto-allocates `GuestCount` free chairs (lowest numbers) or rejects. (2) `Table.Occupy` and `SeatReservation` take `chairIds` and allocate through ChairLifecycle (anonymous "seated, not ordered" group = Draft order, or a new `SeatingHold`). (3) Backfill migration: for each active chair-less dine-in order, allocate its free chairs; flag orders that cannot be allocated.
- **Verification**: Api.Tests `ChairlessOrderOnTable_BlocksOrAllocatesChairs_SoSecondGroupCannotReuseThem`; `SeatReservation_AllocatesReservedChairs_ToTheSeatedParty`.

### FLR-003: MoveOrder within the same table orphans a chair (Occupied with no allocation)
- **Severity**: P1 (data corruption)
- **Evidence**: MoveOrder.cs:96-104 releases the old links in memory. ResolveAndOccupyAsync then checks `exists` with a **DB** query (ChairLifecycle.cs:109), which still sees the old link as active and so skips creating a link. On save the old link becomes inactive while the chair is Occupied.
- **Repro**: Order on T01 chairs {1,2}. `POST /api/orders/{id}/move {TargetTableId=T01, TargetChairNumbers=[2,3]}`. Chair 2 ends up Occupied with no active OrderChair. Settlement never frees it (ChairLifecycle.cs:171-185 iterates links only). The chair is permanently unselectable and the capacity edit is blocked (Table.cs:65).
- **Root cause**: mixes tracked in-memory state with an untracked DB existence check.
- **Fix**: replace with `ChangeOrderChairs(orderId, addChairIds, removeChairIds, rowVersion)`, which diffs the sets in memory. Keep links for chairs in both sets. Use `_db.OrderChairs.Local` plus the loaded `order.OrderChairs` for existence. Add a repair migration: `UPDATE "Chairs" SET "Status"=1 WHERE "Status" IN (2,3) AND NOT EXISTS (SELECT 1 FROM "OrderChairs" oc WHERE oc."ChairId"="Chairs"."Id" AND oc."IsActive")`.
- **Verification**: Api.Tests `MoveOrder_SameTable_OverlappingChairs_KeepsExactlyOneActiveLinkPerOccupiedChair`; invariant test `EveryOccupiedChairHasExactlyOneActiveOrderChair` run after every floor test.

### FLR-004: Payment equals departure; no "paid, still seated" and no cleaning
- **Severity**: P1
- **Evidence**: BillWorkflow.cs:211 calls `ReleaseOrderChairsAsync(..., keepGuestsSeated:false)`. ChairLifecycle.cs:179-183 sets `Chair.Release()` → Free. The table is detached to Available (Table.cs:387-400). `Chair.MarkCleaning` has no caller and `TableStatus` has no Cleaning.
- **Repro**: Group A pays and keeps sitting. Chairs 1-2 show Free immediately and another waiter locks them for a new party.
- **Root cause**: no departure event in the model.
- **Fix**: setting `Floor.ReleaseChairsOn = Payment|Departure` (default Departure). On settle, chairs go to a new `ChairStatus.PaidSeated(6)` with the link still active (still unique-guarded). New command `MarkGroupDeparted(orderId)` → Cleaning (if `Floor.CleaningRequired`) or Free. New command `MarkChairsClean(tableId, chairIds)` → Free. Add `TableStatus.Cleaning(8)` derived when all in-use chairs are Cleaning. Extend the check constraints in a migration.
- **Verification**: Domain.Tests `Chair_PaidSeated_ThenDeparted_ThenCleaned_Transitions`; Api.Tests `PayBillA_WithDepartureMode_KeepsChairsBlockedUntilDeparted_BAndCUntouched`.

### FLR-005: Chair resolution scoped to one table; joined/merged companion chairs cannot be allocated
- **Severity**: P1
- **Evidence**: ChairLifecycle.cs:41-44 (`Where(c => c.TableId == table.Id)`), 52 and 65 ("does not belong to table"). AssignOrderChairs.cs:65-72 and MoveOrder.cs:110 pass a single table. ChairPicker shows only `Table.Chairs` (ChairPicker.razor:190-199), and the companion's picker is hidden (TableDetailsPage.razor:113).
- **Repro**: Merge T02(6) into T01(4) for 10 guests. Locking T02 chair 1 for the party fails. T02 shows 0/6 occupied while 6 people sit there. The picker labels "C1" are ambiguous between tables.
- **Root cause**: allocation is keyed to `order.TableId` and not to a table group.
- **Fix**: `ChairLifecycle.ResolveAndOccupyAsync(Order order, IReadOnlyCollection<int> groupTableIds, IReadOnlyCollection<int> chairIds, IReadOnlyCollection<ChairRef> chairRefs, ...)` with `record ChairRef(int TableId, int Number)`, where `groupTableIds = {primary} ∪ members`. Deprecate bare `ChairNumbers` (accept only when the group has one table). Make ChairPicker render one block per member table with "T01-C1" labels. Publish chair events with each chair's own table code.
- **Verification**: Api.Tests `JoinedTables_PrimaryOrder_CanLockChairsOnBothTables_AndOccupancyIsPerTable`; Client.Tests `ChairPicker_JoinedGroup_RendersQualifiedChairLabelsPerTable`.

### FLR-006: JoinTables groups are never released at settlement or cancel
- **Severity**: P1 (API-only today)
- **Evidence**: ChairLifecycle.cs:214-221 skips `ReleaseCompanionsAsync` whenever an active TableJoin exists, and nothing calls `TableJoin.Unjoin` except Join/Unjoin (grep). The existing test cancels and then unjoins **manually** (tests/HotelPOS.Api.Tests/TableChairOrderAcceptanceTests.cs:169-203).
- **Repro**: Join T01+T02, order on T01, settle. T01 becomes Available while T02 stays Occupied and `MergedIntoTableId=T01`. The next party at T01 inherits T02 (CreateOrder.cs:183 adds its seats).
- **Root cause**: the join lifecycle is not tied to the group's lifecycle.
- **Fix**: on the last active order of the group closing (paid+departed, cancelled or voided), close the table group and unmerge its members in the same transaction. Replace the `hasActiveJoin` skip with `TableGroups.CloseIfIdleAsync(groupId)`.
- **Verification**: Api.Tests `JoinedTables_SettleLastOrder_ReleasesAllMemberTables_AndDeactivatesJoin`.

### FLR-007: MergeOrders destroys kitchen state and has no preview
- **Severity**: P1 (API-only)
- **Evidence**: MergeOrders.cs:110-117 cancels the source's open KOTs while :93-98 moves its Sent items to the target. `AbsorbItem` re-batches them into the target's current batch and keeps their status (Order.cs:137-141), and no ticket is re-created. Cancelled source → `source.Cancel` (119). If the source table had only that order it is detached to Available (138-141) while the moved chair links keep its chairs Occupied. GuestCount is recomputed from a DB sum that still includes the source (133-135). No preview, no same-table/group requirement, no item-status rules.
- **Repro**: A has Dosa (Preparing) and B has Idli (New) on different tables. Merging B into A cancels B's ticket on the KDS, so the Idli is never cooked or tracked. B's table shows Available with occupied chairs.
- **Root cause**: implemented as "move items + cancel source" and not as a re-parenting.
- **Fix**: replace with `ConsolidateOrders(targetOrderId, sourceOrderIds[], expectedRowVersions, reason)` plus `GET api/orders/consolidation-preview`. Re-parent `KitchenOrders.OrderId` and keep item batch and ticket links. Record `OrderConsolidations(SourceOrderId, TargetOrderId, AtUtc, ByUserId)`. Mark the source `Consolidated` (or Cancelled with reason code) without ticket cancel or stock movement. Require the same table group or explicit manager approval. Reject when any order has a bill or payment.
- **Verification**: Api.Tests `Consolidate_PreservesTicketsAndBatches_NoStockMovement_NoKitchenCancel`; `Consolidate_Preview_MatchesCommitResult`.

### FLR-008: Move / Merge / Split bypass ownership, edit lock and row version
- **Severity**: P1
- **Evidence**: MoveOrder.cs:65-68, MergeOrders.cs:63-77 and SplitOrder.cs:65-69 load straight from `_db`. Compare TransferOrder.cs:60-69, which uses `LoadForChangeAsync` (OrderSteps.cs:44) plus `RowVersions.Matches`. Their permission is `OrdersCreate` (a waiter).
- **Repro**: Waiter B posts `/api/orders/merge {Target=B's order, Source=A's order}` and takes another waiter's customer and items.
- **Fix**: route all three through `OrderSteps.LoadForChangeAsync`, honour the edit lock, and require `RowVersion` in `MoveOrderRequest`/`MergeOrdersRequest`/`SplitOrderRequest`. Cross-waiter moves need `Permissions.OrdersManage`.
- **Verification**: Api.Tests `MoveMergeSplit_ByOtherWaiter_Forbidden_AndStaleRowVersion_Conflict`.

### FLR-009: Equal-share order split rewrites real items with synthetic lines (tax and reports wrong)
- **Severity**: P1 (API-only; P0 if exposed)
- **Evidence**: SplitOrder.cs:184-230 cancels every real item (`ReplaceActiveItemsWithSingleLine`) and creates "Equal Share" lines using the **first item's** `MenuItemId` and `TaxRatePercent` (199, 214).
- **Repro**: Order with a 5% item and an 18% item, split in 2. Both parts are taxed at 5%. Item-sales and void reports show real items as cancelled.
- **Fix**: do not split orders by amount. Equal share belongs to bill splitting (Billing split already exists). Remove `SplitOrderMode.EqualShare` or make it allocate per tax rate without cancelling items.
- **Verification**: Api.Tests `SplitOrder_EqualShare_PreservesPerRateTax_AndItemHistory`.

### FLR-010: Seating different groups on one table at the same moment gives a false conflict
- **Severity**: P2
- **Evidence**: `AttachChairOrder` writes `GuestCount` (Table.cs:356), so every group creation updates the Tables row (xmin). The loser hits `DbUpdateConcurrencyException`, which CreateOrder.cs:270-277 turns into "table not available" with group A's summary.
- **Repro**: Two waiters lock T01 chair 1 and chair 3 at the same time. One gets 409 although the chairs do not overlap.
- **Fix**: stop persisting the aggregate `Table.GuestCount`/status on group attach (derive it in queries), or retry the handler once when the only conflicting entity is `Table`. Chair xmin plus the unique index stay the arbiters.
- **Verification**: Api.Tests `ConcurrentLocks_DisjointChairsSameTable_BothSucceed`.

### FLR-011: No command to release or change individual chairs
- **Severity**: P2
- **Evidence**: AssignOrderChairs.cs:79 only adds. The only removal path is MoveOrder (API-only, FLR-003).
- **Repro**: One customer of a 3-seat group leaves early. The chair cannot be freed until the whole bill is paid.
- **Fix**: `ChangeOrderChairs` (see FLR-003). Android "Release chair" on own-order chairs.
- **Verification**: Api.Tests `ReleaseOneChair_FreesOnlyThatChair_OrderKeepsOthers`.

### FLR-012: Abandoned drafts hold chairs and bill letters indefinitely
- **Severity**: P2
- **Evidence**: Android lock creates an empty Draft (TableDetailsPage.razor:503-517, `Submit=false`, no items). The hosted services list (DayEndReminder, ReservationAutoRelease, AuditRetention, Backup, BillClaimCleanup, IdempotencyCleanup) has no draft or hold expiry.
- **Repro**: A waiter locks chairs 3-4, then the phone dies or they navigate away. Chairs 3-4 and letter B stay blocked until a manager cancels.
- **Fix**: `OrderChair.HoldExpiresAtUtc` set for Draft orders with 0 items (setting `Floor.DraftHoldMinutes`, default 10). Add `DraftHoldExpiryService`, which cancels expired empty drafts through `CancelOrderCommand` (system user) and publishes chair events. Show a countdown on the client.
- **Verification**: Api.Tests `EmptyDraftChairHold_ExpiresAndFreesChairsAndLetter`.

### FLR-013: Table status and guest count driven by one pointer order
- **Severity**: P2
- **Evidence**: KitchenSync.cs:45-48 follows only the `CurrentOrderId` order, so B's Ready is never shown on the map. SubmitOrder.cs:119 calls `table.FollowOrder` for **any** order, so B's submit overwrites A's Billing. ChairLifecycle.cs:198-213 recomputes GuestCount only when the paid order is the pointer. GetMyTables.cs:143 shows the table-wide guest count as "my" guests.
- **Fix**: `TableOccupancy.RecomputeAsync(tableId)`: status = most urgent across active groups (Ready > Billing > Preparing > Ordering > Occupied), guests = sum of active groups. Call it from every path that changes group state.
- **Verification**: Api.Tests `TableStatus_ReflectsMostUrgentGroup_AndGuestCountAfterNonPointerGroupPays`.

### FLR-014: Concurrent merge or join can create a cycle
- **Severity**: P2
- **Evidence**: `Table.Merge`/`Join` (Table.cs:95-123, 126-154) mutate only the companion row. Primary eligibility (`IsMerged`) is read stale and the primary's xmin is not touched.
- **Repro**: Terminal 1 merges T02→T01 while terminal 2 merges T01→T02 at the same moment. Each updates a different row, both commit, and T01↔T02 point at each other.
- **Fix**: lock all involved rows `SELECT ... FROM "Tables" WHERE "Id" = ANY(@ids) ORDER BY "Id" FOR UPDATE` (the pattern exists in Infrastructure/Persistence/ShiftLocks.cs:19), or bump the primary's RowVersion. With the table-group schema in (d), the unique active-membership index blocks this structurally.
- **Verification**: Api.Tests `ConcurrentCrossMerge_OnlyOneSucceeds_NoCycle`.

### FLR-015: Three overlapping merge workflows with divergent rules (requirement 7)
- **Severity**: P2
- **Evidence**:
  - **MergeTables** (clients): no TableJoin row, primary must be seated (Table.cs:102), released through TableMerges.
  - **JoinTables** (API only): TableJoin row, `ParentOrderId` captured only at join time (JoinTables.cs:103; `SetParentOrder` has no caller), its own lifecycle bug (FLR-006).
  - **UnmergeTable** on a joined companion leaves the TableJoin active with a stale `TableIdsCsv` (MergeTables.cs:139-143).
  - **MergeOrders** (FLR-007) is a third, unrelated "merge".
  - Unmerge safety checks legacy SeatCodes and the pointer order only (MergeTables.cs:120-137). Unjoin treats Paid orders as open (JoinTables.cs:186-190).
- **Fix**: a single `TableGroup` aggregate (see d) owns join and unjoin rules. MergeTables and JoinTables become thin API aliases to `JoinTablesToGroup`/`RemoveTableFromGroup`. MergeOrders is replaced by `ConsolidateOrders`. Delete the duplicate domain methods (`Table.Merge` vs `Table.Join`).
- **Verification**: Api.Tests `MergeAndJoinEndpoints_ProduceIdenticalGroupState`.

### FLR-016: MoveOrder leaves merged companions attached to an empty primary
- **Severity**: P2
- **Evidence**: MoveOrder.cs:164-167 calls `oldTable.DetachOrder(false)` without `TableMerges.ReleaseCompanionsAsync`. Compare the settle path at ChairLifecycle.cs:216-221.
- **Repro**: Group on T01+T02 (merged) moves to T05. T01 shows Available while T02 stays merged into it.
- **Fix**: moving a group moves its table group (or closes it with explicit confirmation).
- **Verification**: Api.Tests `MoveMergedGroup_ReleasesOrMovesCompanions`.

### FLR-017: Server lets any new group take Reserved or Cleaning chairs
- **Severity**: P2
- **Evidence**: Chair.cs:40-44 accepts Reserved and Cleaning. ResolveAndOccupyAsync never checks reservations. Only the UI guards it (ChairPicker `AllowSelectingReserved`).
- **Repro**: `POST /api/tables/{id}/orders {ChairNumbers:[1]}` on a reserved chair succeeds and the reservation silently loses its seat.
- **Fix**: `Chair.Occupy(bool allowReserved, bool allowCleaning)`. ResolveAndOccupy passes `allowReserved` only when called from `SeatReservation` with a matching `reservationId` or by a manager override.
- **Verification**: Domain.Tests `Chair_Occupy_ReservedRejectedWithoutOverride`; Api.Tests `WalkIn_CannotLockReservedChair`.

### FLR-018: Reservation integrity: chair holds, seating, capacity, overlap race
- **Severity**: P2
- **Evidence**:
  - Chairs are reserved only when a booking is made inside the soon-window (ChairReservationSync.cs:47-52), and no job reserves them later.
  - `ReleaseReservedChairsAsync` with empty chairNumbers frees **all** Reserved chairs on the table, including another reservation's (ChairReservationSync.cs:85).
  - `SeatReservation` requires the whole table Available (SeatReservation.cs:80) and does a dead branch (88).
  - No PartySize vs capacity check (CreateReservation.cs:65-110).
  - Overlap check without a DB constraint (ReservationOverlap.cs:18-25).
  - One TableId only, so no joined-table reservation.
- **Fix**: `ReservationChairs(ReservationId, ChairId)` table replacing the CSV. A hold job marks chairs Reserved at T-window. Release by reservation id only. Capacity validation. A btree_gist exclusion constraint on (ChairId, tstzrange) for Booked rows. `ReservationTables` for multi-table bookings. SeatReservation allocates chairs (FLR-002).
- **Verification**: Api.Tests `Reservation_MadeEarly_ReservesChairsWhenWindowOpens`; `TwoReservationsOnOneTable_CancelOne_KeepsOtherChairsReserved`; `ConcurrentOverlappingReservations_OneRejected`.

### FLR-019: Waitlist "seat" is bookkeeping only
- **Severity**: P2
- **Evidence**: WaitlistHandlers.cs:151-160 loads the table AsNoTracking and does not check status, capacity, OOS or chairs. It neither occupies nor allocates. There is no promotion or notify logic.
- **Fix**: `SeatWaitlistEntry(id, tableId, chairIds)` delegates to the seating command (FLR-002) in the same transaction. Add a `SuggestTablesForWaitlist` query (capacity ≥ guests, free chairs, no reservation inside window).
- **Verification**: Api.Tests `SeatWaitlist_OnOccupiedOrTooSmallTable_Rejected_AndOnFreeTable_AllocatesChairs`.

### FLR-020: `OrderItem.ChairId` is never validated
- **Severity**: P2
- **Evidence**: OrderItemFactory.cs:153 passes `input.ChairId` through without checking it, and OrderConfigurations.cs:79-80 has no FK. SplitOrder ByChair relies on it (SplitOrder.cs ByChair branch).
- **Repro**: A dish is tagged to another group's chair id, or to a chair on another table. Split-by-chair then moves it into the wrong bill.
- **Fix**: validate ChairId ∈ order's active OrderChairs (or table group chairs). Add FK `OrderItems.ChairId → Chairs.Id ON DELETE SET NULL`.
- **Verification**: Api.Tests `ItemChairId_NotOwnedByOrder_Rejected`.

### FLR-021: Join or merge ignores reservations on the companion
- **Severity**: P2
- **Evidence**: `Table.Join` checks `HasOccupiedChairs` (Occupied/AwaitingBill only, Table.cs:139). `Table.Merge` checks status only (Table.cs:107-108). Neither checks upcoming Booked reservations.
- **Fix**: reject (or require override) when a Booked reservation for the companion starts within `ReservedSoonWindowMinutes`.
- **Verification**: Api.Tests `Join_CompanionWithUpcomingReservation_RequiresOverride`.

### FLR-022: The DB-level chair conflict message does not name the chair
- **Severity**: P3
- **Evidence**: CreateOrder.cs:260-264 ("Chair was just taken by another waiter.") and AssignOrderChairs.cs:96-100 (generic). The Chair xmin path returns TableNotAvailable (CreateOrder.cs:270-277).
- **Fix**: on conflict, re-query the active links for the requested chairs and return `ChairConflict{TableCode, ChairNumbers}`. The client keeps the cart (Android already keeps it: OrderBuilderPage local cart).
- **Verification**: Api.Tests `ChairRace_LoserMessageNamesChair`.

### FLR-023: Migration backfill risks
- **Severity**: P3 (UNCONFIRMED for the first risk)
- **Evidence**: Phase35:73-89 inserts OrderChairs per (order, seat letter). Two open orders on one table sharing a seat letter (for example split children) would violate `IX_OrderChairs_ChairId_Active` and fail the migration on a production DB. Phase36:17-23 aggregates **inactive** links into `ChairNumbersCsv`.
- **Fix**: add `AND oc."IsActive"` in the Phase36 CTE for future reruns. For prod upgrade, pre-check duplicates and keep the lowest OrderId.
- **Verification**: Api.Tests migration test seeding split children with the same SeatCode, then `Migrate()`.

### FLR-024: Reducing table capacity deletes allocation history
- **Severity**: P3
- **Evidence**: `SyncChairs` removes chairs above the new count, guarded only by `IsInUse` (Table.cs:65-73), so it removes Reserved chairs too. The FK cascade deletes their OrderChairs history (Phase34 FK_OrderChairs_Chairs_ChairId Cascade). `OrderItem.ChairId` is left dangling.
- **Fix**: soft-disable chairs (`Chair.IsActive`) instead of deleting. Block removal of Reserved chairs. Change the FK to Restrict.

### FLR-025: Group A's order id is broadcast to every terminal
- **Severity**: P3
- **Evidence**: `TableStatusChanged` publishes `OrderId`/`OrderNumber` of `CurrentOrderId` to `RealtimeAudience.All` (TableEvents.cs:20-35), while GetTableMap masks it for non-owners (GetTableMap.cs:161-164). The desktop tile adopts it (TableTileViewModel.cs:220).
- **Fix**: drop OrderId/OrderNumber from the All-audience event and send the owner and privileged roles a scoped event.

---

## (d) Proposed design (minimal, reuses existing pieces)

**Principle**: the source of truth is the Chair for physical seats, the Order for a customer group or bill, and a new **TableGroup** for joined tables. `Table.CurrentOrderId`, `Table.GuestCount`, `Table.Status`, `Table.MergedIntoTableId` and `TableJoin` become derived or compat fields.

### Schema (migration Phase37_TableGroupsChairLifecycle)
- `TableGroups`: `Id`, `PrimaryTableId` FK, `PrimaryOrderId` FK null, `Status` (1 Active, 2 Closed), `OpenedAtUtc`, `ClosedAtUtc`, `xmin`.
- `TableGroupMembers`: `TableGroupId` FK, `TableId` FK, `IsPrimary`, `JoinedAtUtc`, `LeftAtUtc`. **UNIQUE(TableId) WHERE LeftAtUtc IS NULL**, so a table can be in at most one active group, either as primary or as member. This removes cycles and duplicate joins (FLR-014/015).
- `OrderChairs` add: `HoldExpiresAtUtc timestamptz null`, `ReleaseReason smallint null` (Paid/Departed/Moved/Left/Cancelled/Consolidated/Expired). Keep `IX_OrderChairs_ChairId_Active`.
- `Orders` add: `TableGroupId int null` FK, `ConsolidatedIntoOrderId int null`.
- `OrderConsolidations(Id, SourceOrderId, TargetOrderId, ByUserId, AtUtc, Reason)`.
- `ChairStatus` add `PaidSeated=6`. `TableStatus` add `Cleaning=8`. Update `CK_Chairs_Status` and `CK_Tables_Status`.
- `Chairs` add `IsActive bool default true` (soft delete). FK `OrderChairs→Chairs` and new FK `OrderItems.ChairId→Chairs` set to Restrict / SET NULL.
- `ReservationChairs(ReservationId, ChairId)` and `ReservationTables(ReservationId, TableId)`. Exclusion constraint (btree_gist): `EXCLUDE USING gist ("ChairId" WITH =, tstzrange("StartTimeUtc","EndTimeUtc") WITH &&) WHERE ("Status"=1)` on a denormalized `ReservationChairs` row carrying Start/End/Status.
- **Backfill**:
  - Active `TableJoins` and `Tables.MergedIntoTableId` → TableGroups/Members.
  - Deactivate stale joins.
  - Orphan-chair repair (FLR-003 SQL).
  - Chair-less active dine-in orders: allocate free chairs, or log them for manual resolution.
  - `ChairNumbersCsv` → `ReservationChairs`.
- Keep the old columns for one release. `MergedIntoTableId` is maintained by the group commands for older clients.

### Domain and Application
- `TableGroup` aggregate: `Join(Table)`, `Remove(Table)` (refuses while a member chair has an active link), `Close()`. Join/merge rules live **only** here: no OOS, no Billing, no foreign occupied chairs, no upcoming reservation without override.
- `ChairLifecycle`:
  - `ResolveAndOccupyAsync(Order, IReadOnlyCollection<int> groupTableIds, IReadOnlyCollection<int> chairIds, IReadOnlyCollection<ChairRef> refs, ChairOccupyOptions opts, ct)`
  - `ChangeChairsAsync(Order, add, remove, reason, ct)`
  - `MarkPaidAsync(Order, ct)`
  - `MarkDepartedAsync(Order, ct)`
  - `ExpireHoldsAsync(ct)`
- `TableOccupancy.RecomputeAsync(int tableId)` derives Status, GuestCount and the compat CurrentOrderId (oldest active group) from active orders and chairs. It is the only writer of those three fields (FLR-010/013).
- Commands (new or changed):
  - `ChangeOrderChairsCommand(orderId, AddChairIds, RemoveChairIds, RowVersion)`, which replaces the same-table MoveOrder.
  - `MoveOrderCommand(orderId, TargetTableId, TargetChairIds, RowVersion)` through LoadForChange.
  - `MarkGroupDepartedCommand(orderId)`, `MarkChairsCleanCommand(tableId, chairIds)`.
  - `JoinTablesToGroupCommand(primaryTableId, tableIds, overrideReservation)` / `RemoveTableFromGroupCommand(tableId)`. Existing `/merge`, `/unmerge`, `/join`, `/unjoin` routes map onto these.
  - `ConsolidateOrdersCommand(targetOrderId, sourceOrderIds, RowVersions, Reason)` plus `GetConsolidationPreviewQuery`. Deprecate `/api/orders/merge`.
  - `SplitOrderCommand`: remove EqualShare.
  - `SeatPartyCommand(tableId|groupId, chairIds, guestCount, reservationId?, waitlistId?)`. Occupy, SeatReservation and SeatWaitlist delegate to it.
  - `DraftHoldExpiryService` (BackgroundService, 60 s).
- Settings: `Floor.ReleaseChairsOn` (Payment|Departure), `Floor.CleaningRequired`, `Floor.DraftHoldMinutes`.

### API and DTO
- `TableDto`/`TableDetailDto` add `ActiveGroups: [{OrderId?, BillLetter, ChairRefs, WaiterName?, Status, GuestCount}]` (privacy-masked), `TableGroupId`, `GroupTableCodes`, `IsGroupPrimary`.
- `ChairDto` add `TableCode` and `Label` ("T02-C1").
- `CreateTableOrderRequest.ChairNumbers` is accepted only for single-table groups. Add `ChairRefs`.
- Conflict error payload `ChairConflict{TableCode, ChairNumbers, HeldBy?}` (FLR-022).

### Events
- `TableGroupChanged{GroupId, PrimaryTableId, TableIds, TableCodes, PrimaryOrderId, Active}` replaces `TableJoined`, and is also raised by merge and unmerge.
- `ChairStatusChanged` uses each chair's own TableCode.
- `TableStatusChanged` (All audience) drops OrderId/OrderNumber (FLR-025).
- `GroupDeparted{OrderId, TableId, ChairIds}`.

### Clients
- **Desktop**: add group list plus a chair picker on TableDetails. Every order action needs a selected group.
- **Android**: add a per-table chair blocks picker for groups, "Release chair", "Mark departed" and "Clean". Remove the auto-load of `CurrentOrderId` when there is more than one group.

### Backward compatibility
- Old clients keep working through the compat `CurrentOrderId` and `MergedIntoTableId`, which `TableOccupancy` and the group commands keep in sync.
- `/api/orders/merge` returns 410 after one release.

---

## (e) Existing tests (area coverage and gaps)

| Test file | Covers |
|---|---|
| tests/HotelPOS.Api.Tests/TableBillLetterChairSeatingTests.cs | letters and chair lock; second-waiter privacy; **same-chair** race (136); pay releases only that bill |
| tests/HotelPOS.Api.Tests/TableChairOrderAcceptanceTests.cs | chair party flow plus conflict (50); join/unjoin with **cancel then manual unjoin** (169); split by chair or equal share totals only (204); waitlist/auto-release smoke (263) |
| tests/HotelPOS.Api.Tests/SeatGroupApiTests.cs, SeatGroupProductionApiTests.cs | legacy SeatCode groups, merged seat codes, unmerge rules, KOT per seat group, partial payments after unmerge |
| tests/HotelPOS.Api.Tests/Phase27ApiTests.cs:204-300 | capacity limit, merge lock and free-on-leave, unmerge |
| tests/HotelPOS.Api.Tests/FloorOverviewApiTests.cs | My tables; overview without double counting (merged/split/void) |
| tests/HotelPOS.Api.Tests/SeatingLabelDocumentsTests.cs:169 | MoveOrder to a **different** table (label only) |
| tests/HotelPOS.Application.Tests/Floor/ReservationTests.cs, tests/HotelPOS.Domain.Tests/Floor/ReservationTests.cs | reservation CRUD and state machine; seat on occupied table refused |
| tests/HotelPOS.Client.Tests/WaiterScreensTests.cs:383 | builder blocks when all chairs are occupied |

**Gaps (no test exists)**:
- MergeOrders (none at all).
- MoveOrder on the same table or with overlapping chairs.
- Settlement of a JoinTables group.
- Disjoint-chair concurrency on one table.
- Chair-less order or Occupy followed by a chair lock.
- Opening a multi-group table (Android and desktop).
- Reserved-chair takeover by a walk-in.
- Reservation made outside the window.
- Waitlist seat on an occupied table.
- Cyclic or concurrent merge.
- Draft hold expiry.
- Item ChairId ownership.
- The equal-share tax effect.
- An "every Occupied chair has exactly one active link" invariant.
- Any Desktop.Tests coverage of multi-group tables.

Put the new API tests in `tests/HotelPOS.Api.Tests` (`TableGroupApiTests.cs`, `ChairLifecycleApiTests.cs`, `ReservationChairHoldTests.cs`). Put domain transitions in `tests/HotelPOS.Domain.Tests/Floor/ChairTests.cs` and `TableGroupTests.cs`, UI in `tests/HotelPOS.Client.Tests` and `tests/HotelPOS.Desktop.Tests/Tables/`.
