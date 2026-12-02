# Phase 5 — Merged Tables and Cross-Table Orders Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans. Checkbox steps. Update 31/32 after each task.

**Goal:** Ten guests on T01 (4) + T02 (6) = one visit, one order, one bill, chairs on both tables, tables physically
separate on the map, safe consolidation/unmerge — with one rule set replacing MergeTables/JoinTables/MergeOrders (MT1–MT9).

**Architecture:** New `TableGroup` aggregate + `TableGroupMembers` (unique active membership per table ⇒ no cycles, no
duplicate joins). Orders get `TableGroupId`; chair resolution accepts chairs of any member table. Legacy routes map
onto the new commands; `MergedIntoTableId`/`TableJoin` kept in sync for one release. Design: 09 §(d).

**Tech Stack:** .NET 10, EF Core/PostgreSQL, WPF, Blazor.

**Spec:** 04 MT1–MT9; issues FLR-005/006/007(preview)/009/014/015/016/021/023, STK-011.

## Global Constraints
- Migration `Phase40_TableGroups` (after 39). Backfill per 09 §(d) "Backfill"; write the backfill as idempotent SQL and
  log rows it cannot resolve into `evidence/p05-backfill-unresolved.txt` on the test DB run.
- Decisions BD-03 (group closes at departure), BD-27 (`/api/orders/merge` thin wrapper, then 410), BD-28 (no
  equal-share in order split).
- Join rules live **only** in `TableGroup`: refuse OutOfService, Billing, foreign occupied chairs (another group's
  chairs), upcoming reservation within `Reservations.HoldWindowMinutes` unless `overrideReservation` with
  `tables.override` permission.
- Never double-count: any query summing orders over tables must group by `Order.Id`.

## Review Focus
1. Opening T02 (member) loads Order #101 of the primary — never creates a new order (Task 3).
2. Two terminals join T03 into different groups at the same moment → one wins (unique index) (Task 1).
3. Settling #101 frees chairs on both tables and closes the group per BD-03 (Task 4).
4. Consolidating an order with a Preparing ticket keeps the ticket live and deducts no stock (Task 5; 2B rule reused).
5. Floor summary with T01+T02 selected shows ₹ total once (Task 6).

---

### Task 1: TableGroup aggregate + persistence (FLR-014, FLR-015 base)

**Files:** Create `src/HotelPOS.Domain/Floor/TableGroup.cs`, `TableGroupMember.cs`; EF config; migration
`Phase40_TableGroups` (`TableGroups`, `TableGroupMembers` with `UNIQUE(TableId) WHERE LeftAtUtc IS NULL`,
`Orders.TableGroupId` FK null, `Orders.ConsolidatedIntoOrderId` null, `OrderConsolidations`, backfill from active
`TableJoins` + `Tables.MergedIntoTableId`).

**Interfaces:**
```csharp
public sealed class TableGroup : BaseEntity {
  public int PrimaryTableId { get; } public int? PrimaryOrderId { get; } public TableGroupStatus Status { get; } // Active=1, Closed=2
  public IReadOnlyCollection<TableGroupMember> Members { get; }
  public static TableGroup Open(Table primary, DateTime nowUtc);
  public void Join(Table table, DateTime nowUtc);            // DomainException on rule violations above
  public void Remove(Table table, bool tableHasActiveChairs, DateTime nowUtc); // refuses while tableHasActiveChairs
  public void AttachOrder(Order order); public void Close(DateTime nowUtc);
}
```
- [ ] Step 1: Failing Domain tests `Join_RefusesOutOfServiceBillingAndForeignOccupied`, `Remove_RefusedWhileChairsActive`;
  Application `ConcurrentJoinOfTheSameTableIntoTwoGroups_OneWins` (unique index → 409), `JoiningAPrimaryIntoAnotherGroup_IsRefused` (no cycle).
- [ ] Step 2–4 FAIL→implement→PASS. Step 5: commit `feat(floor): TableGroup aggregate with unique active membership`.

### Task 2: One command set; legacy routes mapped (FLR-015, FLR-021, MT6, MT9)

**Files:** `JoinTablesToGroupCommand(int PrimaryTableId, IReadOnlyList<int> TableIds, bool OverrideReservation)`,
`RemoveTableFromGroupCommand(int TableId)`; `MergeTables.cs`/`JoinTables.cs` handlers become thin adapters calling
these and also maintain `MergedIntoTableId` + `TableJoin` rows; event `TableGroupChanged{GroupId, PrimaryTableId,
TableIds, TableCodes, PrimaryOrderId, Active}` (keep raising `TableJoined` for one release).
- [ ] Failing tests covering the MT6 list as a `[Theory]` `JoinScenarios(string scenario, bool allowed, string? errorCode)`:
  two empty; three empty; empty into occupied group; reserved companion within window (refused, allowed with override);
  out-of-service; after partial payment (refused); after full settlement (refused — group closed); duplicate join
  (idempotent no-op); cyclic (refused); unrelated occupied table (refused, `TABLE_HAS_OTHER_GUESTS`).
- [ ] Implement → PASS → commit `feat(floor): single join/merge rule set; legacy routes delegate (FLR-015/021)`.

### Task 3: Cross-table chairs and one order (FLR-005, MT1, MT2, MT4)

**Files:** `ChairLifecycle.ResolveAndOccupyAsync(Order order, IReadOnlyCollection<int> groupTableIds, IReadOnlyCollection<int> chairIds, IReadOnlyCollection<ChairRef> refs, CancellationToken ct)`
with `public readonly record struct ChairRef(string TableCode, int ChairNumber)`; `CreateOrder`/`AppendOrderItems`
resolve the target order for a member table as the group's `PrimaryOrderId` (never a new order) — if a member table
already has its own active order, return `TABLE_GROUP_HAS_SEPARATE_ORDER` and point to consolidation (Task 5);
`CreateTableOrderRequest.ChairRefs` (new), `ChairNumbers` only valid when the group has one table.
- [ ] Failing tests: `TenGuests_T01FourPlusT02Six_OneOrderWithChairsOnBothTables`, `OpeningMemberTable_ReturnsThePrimaryOrder`,
  `ChairOneOnT01AndChairOneOnT02_AreDistinct`, `ChairOfATableOutsideTheGroup_IsRefused`.
- [ ] Implement → PASS → commit `feat(orders): joined tables share one order; qualified chair refs (FLR-005)`.

### Task 4: Serving location + settlement across tables (MT1, MT5, FLR-006, FLR-016)

**Files:** `OrderItem.ServingTableId int NULL` (FK Tables, in `Phase40_TableGroups`; if 40 was
already applied to a shared DB, add `Phase40b_ServingTable` instead — never edit an applied migration), `OrderItemInput.ServingTableId`, KOT print + KDS card group lines by serving table ("T01: Dosa ×4 / T02:
Idli ×6"); settlement/cancel/void/departure release chairs on all member tables and close the group per BD-03
(FLR-006); `MoveOrderCommand` moves the whole group or refuses (FLR-016).
- [ ] Failing tests: `KotLinesCarryServingTable`, `SettlingSharedOrder_FreesChairsOnBothTables_AndClosesGroupAtDeparture`,
  `MovingAGroupedOrder_MovesAllMembersOrIsRefused`; Desktop/Client print-format test for the KOT layout.
- [ ] Implement → PASS → commit `feat(kitchen): per-item serving table; group-wide release (FLR-006/016, MT5)`.

### Task 5: Explicit consolidation with preview (FLR-007, MT7)

**Files:** `GetConsolidationPreviewQuery(int TargetOrderId, IReadOnlyList<int> SourceOrderIds)` →
`ConsolidationPreviewDto { lines moved, tickets moved (status), bills affected, guests, warnings[] }`;
`ConsolidateOrdersCommand(int TargetOrderId, IReadOnlyList<int> SourceOrderIds, IReadOnlyDictionary<int,string> RowVersions, string Reason)`
(perm `orders.merge`, Manager or owning waiter of all sources) — reuses 2B ticket reassignment, no stock call, writes
`OrderConsolidations`, sets `ConsolidatedIntoOrderId`; refuses sources with requested bills unless withdrawn (Phase 6)
or any payment. `/api/orders/merge` → wrapper (BD-27). UI: "Combine orders" on both clients shows the preview then confirm.
- [ ] Failing tests: `Preview_ListsLinesTicketsAndWarnings`, `Consolidate_KeepsOriginalOrderAndKotReferences`,
  `Consolidate_RefusedAfterAnyPayment`, `Consolidate_ByWaiterWhoDoesNotOwnAllSources_IsRefused`.
- [ ] Implement → PASS → commit `feat(orders): explicit consolidation with preview (FLR-007, MT7)`.

### Task 6: Unmerge, map visuals, no double counting (MT3, MT8)

- `RemoveTableFromGroup` only when the table has no active chairs of the group; otherwise UI offers "Move guests" (Phase 4 ChangeOrderChairs).
- Floor DTO per table: `TableGroupId`, `GroupTableCodes`, `IsGroupPrimary`, shared order number, own capacity + own
  occupied count. Desktop map + Android map draw a link badge "⛓ G1 · #101 · with T02" on each member (no merged
  big tile). Combined guests/amount shown only on the primary's detail panel.
- Floor summary + reports group by order id. Test `FloorSummary_JoinedTables_CountOrderOnce`,
  `Unmerge_WithSeatedGuests_IsRefused`, VM/bUnit tile text tests.
- [ ] Failing → implement → PASS → commit `feat(floor-ui): joined tables stay separate on the map (MT3, MT8)`.

### Task 7: Remove equal-share order split (FLR-009, STK-011, BD-28)

- `SplitOrderCommand` loses `EqualShare` mode (API returns 400 `USE_BILL_SPLIT`); existing share lines flagged
  `IsShareLine` (backfill `ItemName LIKE 'Equal Share %'`), excluded from item reports and never restocked.
- Tests `OrderSplit_EqualShareIsRejected`, `ExistingShareLines_AreNotRestockedOnCancel`. Commit.

### Task 8: Phase gate
- [ ] Build; 5 test projects; scenario rows S-MERGE-01..13 in 08 linked to tests; update 03/09/10/28/31/32/39; write
  `10_MERGED_TABLE_WORKFLOW.md` (final rules + diagrams of states); commit.
