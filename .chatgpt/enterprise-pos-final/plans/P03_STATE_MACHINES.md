# Phase 3 — State Machines and Transition Matrix Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans. Checkbox steps. Update 31/32 after each task.

**Goal:** One documented, test-pinned set of state machines; kitchen flow New → Accept(=Preparing) → Ready → Picked
with an explicit pickup kind; table status derived from *all* active groups by a single writer.

**Architecture:** Keep persisted enum ints (never renumber; only append). Add `PickupKind` discriminator instead of a
new status. Introduce `TableOccupancy` as the only writer of `Table.Status/GuestCount/CurrentOrderId`.

**Tech Stack:** .NET 10, EF Core/PostgreSQL, xUnit + FluentAssertions.

**Spec:** 04 (G5, KT1, KT4, TC1, TC6); 14 §a.1 + §d.1; 09 §a "Statuses" + FLR-013.

## Global Constraints
- Enum values: `OrderStatus` 1–11, `KitchenOrderStatus` 1–6, `TableStatus` 1–7, `ChairStatus` 1–5 stay as they are.
  New values are appended only (this phase: none for kitchen; `TableStatus.Cleaning = 8` is added in Phase 4).
- Migration name: `Phase38_KitchenPickupKind` (after 2B's 37).
- Old clients calling `/start`, `/complete`, `/pickup` keep working.

## Review Focus
1. A ticket persisted as `Accepted` (old data) must still be movable to Ready and show in the Preparing column.
2. Table with group A Ready and group B Ordering must show Ready (most urgent), not follow group A only.
3. Table whose only group is paid but still seated (Phase 4) must not show Available — covered by Phase 4; here assert
   "no active order + no occupied chair ⇒ Available" only.
4. Settled-handover tickets must not appear in the waiter's "Picked by me" history.
5. `/complete` by Cashier must still be refused (rule tightened further in Phase 8).

---

### Task 1: Transition matrix doc pinned by tests

**Files:**
- Create: `.chatgpt/enterprise-pos-final/07_STATE_TRANSITION_MATRIX.md` — one table per machine (Order, KitchenOrder,
  Bill, Payment, CashShift, Chair, Table, Reservation, WaitlistEntry): from → to, trigger command, role/permission,
  side effects (stock, events, chairs). Read the transitions from `OrderStateMachine.cs`, `KitchenOrder.cs`
  (`KitchenOrderStateMachine`), `Bill.cs`, `CashShift.cs`, `Chair.cs`, `Table.cs`, `Reservation.cs`.
- Create: `tests/HotelPOS.Domain.Tests/StateMachines/TransitionMatrixTests.cs`

- [ ] **Step 1:** Write `[Theory]` tests `KitchenTransitions_MatchTheDocumentedMatrix(from, to, allowed)` and
  `OrderTransitions_MatchTheDocumentedMatrix(from, to, allowed)` enumerating **every** (from,to) pair with the expected
  bool copied from the doc table (so a code change without a doc change fails).
- [ ] **Step 2:** Run `dotnet test tests/HotelPOS.Domain.Tests --filter TransitionMatrix` → PASS against current code
  (this task documents; it must pass first). Fix the doc, not the code, where they differ — and add a row to 03 if the
  code behaviour is wrong.
- [ ] **Step 3:** Commit `docs(domain): state transition matrix pinned by tests`.

### Task 2: Accept goes straight to Preparing (KT1, KIT-009 server part)

**Files:** Modify `src/HotelPOS.Domain/Kitchen/KitchenOrder.cs:69-86`; `KitchenOrderStateMachine` allowed set;
`src/HotelPOS.Application/Features/Kitchen/*` Accept handler; Test `tests/HotelPOS.Domain.Tests` + Application `Kitchen/KitchenTests.cs`.

**Interfaces:** `KitchenOrder.Accept(int userId, DateTime nowUtc)` → `Status = Preparing`, sets `AcceptedAt/By` and
`StartedAt`. `Start(...)` stays (New|Accepted → Preparing) for old clients. Allowed: `Accepted → Preparing|Ready|Cancelled`.

- [ ] **Step 1:** Failing tests `Accept_MovesANewTicketDirectlyToPreparing_AndStampsStartedAt`,
  `LegacyAcceptedTicket_CanBeMarkedReady`, update matrix row in 07 + Task 1 theory data for `New → Preparing` via Accept.
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** Domain + `--filter FullyQualifiedName~Kitchen` PASS.
- [ ] **Step 5:** Commit `feat(kitchen): Accept starts preparation immediately (KT1)`.

### Task 3: Pickup kind (KIT-004)

**Files:** Create `src/HotelPOS.Contracts/Enums/PickupKind.cs`; modify `KitchenOrder.cs` (`Complete`, `CloseOnSettle`,
new `HandOver`), EF config (`KitchenOrders.PickupKind smallint NULL`), migration `Phase38_KitchenPickupKind`,
`KitchenOrderDto` (+`PickupKind`), Picked-history query (filter `PickupKind == WaiterPickup` for "picked by me").

**Interfaces:**
- `public enum PickupKind { WaiterPickup = 1, CounterHandover = 2, SettledHandover = 3, ManagerOverride = 4 }`
- `KitchenOrder.Complete(int userId, DateTime nowUtc, PickupKind kind = PickupKind.WaiterPickup)`
- `KitchenOrder.HandOver(int userId, DateTime nowUtc)` — Ready → Completed, `CounterHandover` (command in Phase 8).
- `KitchenOrder.CloseOnSettle` (from 2B: Ready only) → `SettledHandover`.
- Backfill SQL: `UPDATE "KitchenOrders" k SET "PickupKind" = CASE WHEN EXISTS (SELECT 1 FROM "UserRoles" ur JOIN "Roles" r ON r."Id"=ur."RoleId" WHERE ur."UserId"=k."CompletedBy" AND r."Name" IN ('Waiter','Manager')) THEN 1 ELSE 3 END WHERE k."Status" = 5;`

- [ ] **Step 1:** Failing tests: Domain `Complete_RecordsWaiterPickup`, `CloseOnSettle_RecordsSettledHandover`;
  Application `PickedHistoryForWaiter_ExcludesSettledHandovers`.
- [ ] **Step 2:** FAIL. **Step 3:** Implement + migration. **Step 4:** PASS (Domain, Application Kitchen filter).
- [ ] **Step 5:** Commit `feat(kitchen): record how a ticket left the pass (KIT-004)`.

### Task 4: Table status from all active groups — single writer (FLR-013)

**Files:**
- Create: `src/HotelPOS.Domain/Floor/TableOccupancy.cs`
- Modify: every caller of `Table.FollowOrder`, `Table.FollowKitchen`, `Table.AttachChairOrder`, direct
  `CurrentOrderId`/`GuestCount` writes (grep in Application; expected: CreateOrder, SubmitOrder, KitchenSync,
  BillWorkflow, CancelOrder, VoidBill, ChairLifecycle, MoveOrder, MergeOrders, MergeTables, JoinTables).
- Test: `tests/HotelPOS.Domain.Tests/Floor/TableOccupancyTests.cs`, Application `Floor/FloorTests.cs`.

**Interfaces:**
```csharp
public sealed record GroupState(int OrderId, OrderStatus Status, int GuestCount, DateTime OpenedAtUtc, bool AnyTicketReady);
public static class TableOccupancy
{
    // Status priority (most actionable first): Ready > Billing > Preparing > Ordering > Occupied; no groups and no
    // occupied/awaiting-bill chairs ⇒ Available; OutOfService is preserved. CurrentOrderId = oldest active group (compat).
    public static void Apply(Table table, IReadOnlyCollection<GroupState> activeGroups, int occupiedChairCount);
}
// Application: Task RecomputeAsync(int tableId, CancellationToken ct) in src/HotelPOS.Application/Features/Floor/TableOccupancyService.cs
```
Status mapping per group: Draft/Submitted(no ticket)→Ordering; Submitted/Accepted/Preparing→Preparing;
Ready or AnyTicketReady→Ready; BillRequested/Billed→Billing; Served→Occupied.

- [ ] **Step 1:** Failing tests: `TwoGroups_ReadyAndOrdering_TableShowsReady`, `OneGroupPaidOut_OtherStillPreparing_TableShowsPreparing`,
  `NoGroups_NoOccupiedChairs_TableAvailable`, `GuestCount_IsTheSumOfActiveGroups`, `CurrentOrderId_IsTheOldestActiveGroup`;
  Application `SettlingGroupA_LeavesTableBusyWhileGroupBIsSeated` (end-to-end through handlers).
- [ ] **Step 2:** FAIL. **Step 3:** Implement `Apply`; replace the scattered writers with `RecomputeAsync` called at
  the end of each handler (inside the transaction). Delete `FollowOrder`/`FollowKitchen` once no caller remains.
- [ ] **Step 4:** Run Domain + Application (full Application project, ~7 min) → PASS.
- [ ] **Step 5:** Commit `refactor(floor): table status derived from all active groups by one writer (FLR-013)`.

### Task 5: Clients follow the new flow (KIT-009 client part)

**Files:** desktop kitchen board view/viewmodel, `Client.Shared` kitchen page(s): remove "Start preparing" button and
Accepted column (Accepted tickets render in Preparing); pickup buttons visible only for Waiter/Manager roles (until
Phase 12 capabilities). Tests: Desktop VM test `KitchenBoard_HasNoStartButton_AndShowsAcceptedInPreparing`; Client
bUnit equivalent.
- [ ] Failing tests → implement → PASS → commit `feat(kitchen-ui): Accept/Ready only; no intermediate buttons (KIT-009)`.

### Task 6: Phase gate
- [ ] Build; run all 5 test projects one at a time; save `evidence/p03-tests.txt`; update 03, 07, 28, 31, 32, 39; commit.
