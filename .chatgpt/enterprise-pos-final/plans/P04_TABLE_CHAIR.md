# Phase 4 — Tables, Chairs and Independent Customer Groups Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans. Checkbox steps. Update 31/32 after each task.

**Goal:** Every dine-in group owns real chairs; chairs cannot be double-allocated; one group's payment, move or
departure never disturbs another group at the same table (TC1–TC8).

**Architecture:** Chair state is authoritative for physical seats; `OrderChairs` (existing, unique active per chair)
is the allocation. New lifecycle states PaidSeated/Cleaning, draft holds with expiry, one `SeatParty` entry point for
walk-in/reservation/waitlist, and pessimistic table-row locking for seating so concurrent groups on one table don't
false-conflict. Design source: 09 §(d) "Schema", "Domain and Application", "API and DTO", "Events", "Clients".

**Tech Stack:** .NET 10, EF Core/PostgreSQL (`SELECT … FOR UPDATE`, partial unique indexes, btree_gist exclusion),
WPF MVVM, Blazor Razor.

**Spec:** 04 TC1–TC8, RS1; 09 issues FLR-002/003/004/008/010/011/012/017/018/019/020/022/024/025.

## Global Constraints
- Decisions BD-01 (release at departure; PaidSeated; auto-release 15 min; CleaningRequired=false), BD-02 (draft hold 20 min).
- Migration `Phase39_ChairLifecycle` (after 37, 38). Append enum values only: `ChairStatus.PaidSeated = 6`,
  `TableStatus.Cleaning = 8`; update the `CK_Chairs_Status` / `CK_Tables_Status` check constraints.
- `TableOccupancy.RecomputeAsync` (Phase 3) is the only writer of table status/guests/CurrentOrderId — call it, don't bypass it.
- Keep `IX_OrderChairs_ChairId_Active` (the real double-allocation guard).

## Review Focus
1. Two waiters lock the same chair at the same moment → exactly one succeeds; loser's error names "T01-C3" (Task 3).
2. Two waiters seat **different** chairs of the same table at the same moment → both succeed (Task 3, FLR-010).
3. Group A pays → A's chairs PaidSeated, B and C untouched, table not Available (Task 2).
4. Desktop dine-in order without explicit chairs → server allocates guest-count free chairs or refuses if not enough (Task 4).
5. Moving a group to overlapping chairs on the same table → no orphan Occupied chair (Task 5).

---

### Task 1: Schema + settings

**Files:** `src/HotelPOS.Domain/Orders/OrderChair.cs` (+`HoldExpiresAtUtc`, `ReleaseReason`), `src/HotelPOS.Domain/Floor/Chair.cs`
(+`IsActive`, `MarkPaidSeated`, `MarkCleaning` used, `MarkClean`), enums, EF configs (`FloorConfigurations.cs`,
`OrderConfigurations.cs`; FK `OrderItems.ChairId → Chairs` ON DELETE SET NULL; FK `OrderChairs.ChairId` Restrict),
migration `Phase39_ChairLifecycle` with orphan-repair SQL from 09 FLR-003, `SettingKeys` (`Floor.ReleaseChairsOn`,
`Floor.PaidSeatedReleaseMinutes`, `Floor.CleaningRequired`, `Floor.DraftHoldMinutes`) seeded with BD defaults.

**Interfaces:** `public enum ChairReleaseReason : short { Paid = 1, Departed = 2, Moved = 3, Left = 4, Cancelled = 5, Consolidated = 6, Expired = 7 }`

- [ ] Step 1: Failing Domain tests `Chair_FreeToOccupiedToPaidSeatedToCleaningToFree`, `Chair_OccupyRefusesPaidSeatedAndCleaning`.
- [ ] Step 2: FAIL → Step 3: implement + migration → Step 4: Domain PASS; Api.Tests migration test PASS.
- [ ] Step 5: Commit `feat(floor): chair lifecycle schema (paid-seated, cleaning, holds)`.

### Task 2: Payment ≠ departure (FLR-004, TC6, TC8)

**Files:** `src/HotelPOS.Application/Features/Floor/ChairLifecycle.cs` (new `MarkPaidAsync`, `MarkDepartedAsync`,
`MarkChairsCleanAsync`), `BillWorkflow.cs:211` (settle calls `MarkPaidAsync` when `ReleaseChairsOn=Departure`),
new commands `MarkGroupDepartedCommand(int OrderId)` (`POST api/orders/{id}/departed`, perm `orders.create`, owner or
manager) and `MarkChairsCleanCommand(int TableId, IReadOnlyList<int> ChairIds)` (`POST api/tables/{id}/chairs/clean`),
`src/HotelPOS.Api/Hosting/PaidSeatedReleaseService.cs` (BackgroundService, 60 s tick, departs groups paid more than
`PaidSeatedReleaseMinutes` ago). Events `ChairStatusChanged` per chair, `GroupDeparted{OrderId, TableId, ChairIds}`.

- [ ] Step 1: Failing Application tests: `PayingGroupA_LeavesBAndCUntouched_AndAChairsPaidSeated` (T01 4 chairs: A=C1+C2,
  B=C3, C=C4 — the spec example), `DepartedGroup_FreesOnlyItsChairs`, `CleaningRequired_DepartedChairsGoToCleaningUntilMarkedClean`,
  `PaidSeatedGroup_IsAutoDepartedAfterTheConfiguredMinutes` (TestClock), `NewGroupCannotTakePaidSeatedChairs`.
- [ ] Step 2: FAIL → 3: implement → 4: `--filter "FullyQualifiedName~Floor|FullyQualifiedName~Billing"` PASS → 5: commit
  `feat(floor): payment marks chairs paid-seated; departure releases them (FLR-004)`.

### Task 3: Seating concurrency + clear conflicts (TC5, FLR-010, FLR-022)

**Files:** `ChairLifecycle.ResolveAndOccupyAsync` — lock the table row first
(`SELECT 1 FROM "Tables" WHERE "Id" = @id FOR UPDATE` via `IAppDbContext.LockTableAsync(int tableId, ct)`), then
re-read chair statuses; translate unique-violation on `IX_OrderChairs_ChairId_Active` into
`AppErrors.ChairConflict(ChairConflictDto)`; `src/HotelPOS.Contracts/Floor/ChairConflictDto.cs`
`{ string TableCode; IReadOnlyList<int> ChairNumbers; IReadOnlyList<string> ChairLabels; string? HeldByBillLetter }`;
`ChairDto` + `TableCode`, `Label` ("T01-C3").
Clients: on `CHAIR_CONFLICT` keep the cart, refresh chairs, toast "Chair T01-C3 was just taken — pick another".

- [ ] Step 1: Failing tests: `TwoWaitersSameChairConcurrently_OneWins_LoserGetsChairConflictNamingTheChair` (two scopes,
  `Task.WhenAll`), `TwoWaitersDifferentChairsSameTableConcurrently_BothSucceed`; Client bUnit `ChairConflict_KeepsTheCart`.
- [ ] Step 2–4: FAIL → implement → PASS. Step 5: commit `fix(floor): serialize seating per table; conflicts name the chair (FLR-010/022)`.

### Task 4: Every dine-in group has chairs; one seating entry point (FLR-002, FLR-017, FLR-019, FLR-020)

**Files:** `CreateOrder.cs` (dine-in: if no chairs given, allocate `GuestCount` free chairs lowest-number-first; not
enough → `AppErrors.NotEnoughChairs(free, requested)`), new `SeatPartyCommand(int TableId, IReadOnlyList<int> ChairIds, int GuestCount, int? ReservationId, int? WaitlistEntryId)`
used by Occupy, SeatReservation, SeatWaitlist; Reserved chairs only for the matching reservation; Cleaning chairs never;
`OrderItem.ChairId` must be one of the order's active chairs (else validation error).
Desktop: add chair picker to `Modules/Tables/TableDetails*` and the new-order flow (reuse the Android ChairPicker logic
as a WPF `ChairPickerControl`: chair tiles with label, status chip, group letter; free chairs selectable only).

- [ ] Step 1: Failing tests: `DineInWithoutChairs_AllocatesGuestCountFreeChairs`, `DineInNeedingMoreChairsThanFree_IsRefused`,
  `ReservedChair_OnlyTheReservationCanTakeIt`, `WaitlistSeat_AllocatesChairs`, `ItemChairMustBelongToTheOrder`;
  Desktop VM `NewOrderOnSharedTable_ShowsOccupiedChairsDisabled`.
- [ ] Step 2–4 → Step 5 commit `feat(floor): every dine-in group holds real chairs; single seating path (FLR-002/017/019/020)`.

### Task 5: Change chairs, leave early, move — safely (FLR-003, FLR-008, FLR-011, FLR-016 part)

**Files:** new `ChangeOrderChairsCommand(int OrderId, IReadOnlyList<int> AddChairIds, IReadOnlyList<int> RemoveChairIds, ChairReleaseReason Reason, string RowVersion)`
(`POST api/orders/{id}/chairs`); `MoveOrderCommand` now goes through `LoadForChangeAsync` (ownership, edit lock, row
version) and only moves across tables (same table ⇒ ChangeOrderChairs); `SplitOrder`, `MergeOrders` also through
`LoadForChangeAsync`. A group must keep ≥1 chair (else "Mark departed").

- [ ] Step 1: Failing tests: `ChangeChairs_OverlappingSet_LeavesNoOrphanOccupiedChair` (C1,C2 → C2,C3),
  `CustomerLeavesEarly_ReleasesOneChair_GroupKeepsTheRest`, `AnotherWaiter_CannotMoveMyGroup_ManagerCan`,
  `MoveWithStaleRowVersion_Conflicts`.
- [ ] Step 2–4 → Step 5 commit `feat(floor): change/release individual chairs; move honours ownership and locks (FLR-003/008/011)`.

### Task 6: Draft holds expire (FLR-012, TC7 "abandoned draft")

**Files:** `OrderChair.HoldExpiresAtUtc` set to now + `DraftHoldMinutes` for Draft orders, refreshed on every draft
change; `src/HotelPOS.Api/Hosting/DraftHoldExpiryService.cs` (60 s) cancels expired **empty** drafts and releases
chairs/bill letters of drafts with items (keeps the draft order, chairs `ReleaseReason=Expired`, audit row).
- [ ] Failing test `AbandonedDraft_ReleasesChairsAfterTheHoldWindow` (TestClock) → implement → PASS → commit.

### Task 7: Reservations integrity (FLR-018, FLR-021 prerequisite)

**Files:** `ReservationChairs(ReservationId, ChairId, StartTimeUtc, EndTimeUtc, Status)` with
`CREATE EXTENSION IF NOT EXISTS btree_gist` and exclusion constraint from 09 §(d); backfill from `ChairNumbersCsv`;
`CreateReservation`/`UpdateReservation` write rows; capacity check vs party size; overlapping booking → 409 naming chairs.
- [ ] Failing tests `OverlappingReservationsForTheSameChair_AreRefused`, `ConcurrentBookingsSameChair_OneWins`,
  `PartyLargerThanSelectedChairs_IsRefused` → implement → PASS → commit.

### Task 8: Privacy + history (FLR-024, FLR-025)

- Capacity reduction soft-deletes chairs (`IsActive=false`) and refuses while a chair is allocated.
- `TableStatusChanged` (audience All) carries no OrderId/OrderNumber; group details come from the table query with
  masking. Tests `ReducingCapacity_KeepsAllocationHistory`, `TableStatusEvent_HasNoOrderIdentity`. Commit.

### Task 9: Floor UI shows groups (TC3, UX9)

**Files:** desktop table map tile + Android table card: occupied/total chairs ("3/4"), per-chair chip with bill letter,
PaidSeated/Cleaning states with icon + label; tapping an occupied chair opens that group if permitted (Phase 2B
masking rule), else shows "Occupied — Bill B".
- [ ] bUnit + VM tests for tile text "3/4 seated · A B" and chair-tap routing → implement → PASS → commit.

### Task 10: Phase gate
- [ ] Build; all 5 test projects; scenario rows S-SEAT-01..14 in 08 marked with test names; update 03/09/28/31/32/39; commit.
