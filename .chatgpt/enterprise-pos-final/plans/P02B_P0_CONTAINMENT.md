# Phase 2B — P0 Containment Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (native, Sonnet) task-by-task. Steps use
> checkbox (`- [ ]`) syntax. Update 31_MASTER_IMPLEMENTATION_CHECKLIST.md and 32_IMPLEMENTATION_STATE.md after each task.

**Goal:** Stop the six confirmed money/kitchen/wrong-customer P0 defects with small, root-cause fixes before the larger
redesign phases (spec §30: "do not delay correctness fixes").

**Architecture:** Targeted fixes inside existing handlers and domain methods; one additive migration (`OrderBatchKeys`).
No UI redesign here — the full group/draft UX comes in Phases 4–6.

**Tech Stack:** .NET 10, EF Core + PostgreSQL, xUnit + FluentAssertions, `DatabaseTestBase` (tests/HotelPOS.Application.Tests/Support).

**Spec:** `../04_BUSINESS_REQUIREMENTS_MATRIX.md` (TC3, AO5, DR3, KT1, PS4, ST3). Evidence: 09, 11, 14, 16, 17 docs.

## Global Constraints
- All paths relative to `Restaurant_Pos/`. Branch `feature/enterprise-restaurant-pos-final`.
- Migrations additive only; next name `Phase37_OrderBatchKeys` (renumber if a later phase already took 37).
- Never change a test's existing assertion to make it pass; add new tests.
- Run only the affected test project while working; full suite once at the end of the phase (see 00 for env setup).
- Decisions used: BD-04 (payment never closes unprepared tickets), BD-27 (merge kept but safe).

## Review Focus
1. Payment for a takeaway whose ticket is still New → ticket must stay on the KDS (Task 2 test).
2. Expected cash after a *full* cash refund must equal the worked example 6400 (Task 1 test).
3. Append A retried after append B committed → no third batch (Task 3 test).
4. Merging a source whose ticket is Preparing → ticket keeps its status under the target order (Task 4 test).
5. Android table with two active groups → no order auto-opens (Task 5 test).

---

### Task 1: Full refunds no longer double-subtract (SHF-001, RPT-001)

**Files:**
- Modify: `src/HotelPOS.Application/Features/Shifts/ShiftSteps.cs:94` and `:290`
- Modify: `src/HotelPOS.Infrastructure/Persistence/ReportQueries.cs:208` and every other money aggregation that filters
  `PaymentRecordStatus.Completed` (grep `PaymentRecordStatus.Completed` in Application + Infrastructure; list each
  changed site in the commit message). Leave non-aggregation checks (e.g. "can this payment be refunded") unchanged.
- Test: `tests/HotelPOS.Application.Tests/Cash/ShiftTests.cs`

**Interfaces:**
- Produces: `public static class PaymentCounting { public static bool CountsTowardMoney(PaymentRecordStatus s) => s != PaymentRecordStatus.Voided; }`
  in `src/HotelPOS.Domain/Cash/PaymentCounting.cs` (SQL sites use `"Status" <> 3` with a comment pointing to it).

- [ ] **Step 1: Write the failing test** `ExpectedCash_AfterAFullCashRefund_MatchesTheDrawer_WorkedExample6400`:
  open shift with float 2000; settle cash bills totalling 5000 (one of them exactly 500); settle UPI 8000 and card 3000;
  pay-in 200; pay-out 300; fully refund the 500 cash payment. Assert `breakdown.Expected == 6400m`,
  `breakdown.CashSales == 5000m`, `breakdown.CashRefunds == 500m`, non-cash net UPI 8000 / card 3000.
  Add `PaymentsReport_AfterFullRefund_ShowsGross5000Refund500Net4500ForCash` in `tests/HotelPOS.Application.Tests/Reports/`.
- [ ] **Step 2:** Run `dotnet test tests/HotelPOS.Application.Tests --filter "FullCashRefund|AfterFullRefund"` → FAIL (5900).
- [ ] **Step 3:** Replace the `== Completed` filters with `CountsTowardMoney` / `<> Voided`.
- [ ] **Step 4:** Same filter → PASS; then `--filter "FullyQualifiedName~Cash|FullyQualifiedName~Reports"` → PASS.
- [ ] **Step 5:** Commit `fix(cash): count fully refunded payments so refunds are not subtracted twice (SHF-001, RPT-001)`.

### Task 2: Payment never force-completes unprepared kitchen tickets (BIL-001, KIT-002)

**Files:**
- Modify: `src/HotelPOS.Domain/Kitchen/KitchenOrder.cs:114` (`CloseOnSettle`)
- Modify: `src/HotelPOS.Application/Features/Billing/BillWorkflow.cs:199-209`
- Modify: `src/HotelPOS.Application/Features/Kitchen/KitchenSync.cs` (`Recompute`) — close a Paid order when its last
  live ticket completes.
- Test: `tests/HotelPOS.Application.Tests/Billing/BillingTests.cs`, `tests/HotelPOS.Domain.Tests/` (KitchenOrder)

**Interfaces:**
- Produces: `KitchenOrder.CloseOnSettle(int userId, DateTime nowUtc)` — acts **only** on `Ready` tickets; New/Accepted/
  Preparing untouched. `Order.HasLiveKitchenWork` is computed by the caller as
  `tickets.Any(t => t.Status is New or Accepted or Preparing)`.

- [ ] **Step 1: Failing tests:**
  - Domain: `CloseOnSettle_LeavesNewAndPreparingTicketsOpen_AndClosesOnlyReady`.
  - Application: `SettlingATakeawayBeforeItIsCooked_KeepsTheTicketOnTheKitchenBoard` — create takeaway (submit), request
    bill, pay full cash; assert ticket status `New`, order status `Paid` (not Closed), ticket still returned by the
    kitchen board query; then kitchen Accept → Ready → handover/complete; assert order becomes `Closed` when
    `AutoCloseOnFullPayment` is true.
  - Application: `SettlingADineInWithReadyFood_ClosesReadyTicketsAsSettledHandover` (existing behaviour for Ready kept).
- [ ] **Step 2:** Run the three tests → FAIL.
- [ ] **Step 3:** `CloseOnSettle` guards `Status == Ready`. In `BillWorkflow` call `order.Close(now)` only when no live
  ticket remains; otherwise leave it `Paid`. In `KitchenSync.Recompute`, after applying the derived status, if
  `order.Status == Paid` and no live ticket remains and the setting `AutoCloseOnFullPayment` is true → `order.Close`.
  Ensure `OrderStatusDeriver`/`ApplyKitchenStatus` never moves a Paid order backwards (add a guard + test
  `ApplyKitchenStatus_DoesNotDemoteAPaidOrder`).
- [ ] **Step 4:** Tests PASS; run `--filter "FullyQualifiedName~Billing|FullyQualifiedName~Kitchen"` → PASS.
- [ ] **Step 5:** Commit `fix(billing): payment no longer completes unprepared kitchen tickets (BIL-001, KIT-002)`.

### Task 3: Durable per-append idempotency (ORD-001)

**Files:**
- Create: `src/HotelPOS.Domain/Orders/OrderBatchKey.cs`, EF config in `src/HotelPOS.Infrastructure/Persistence/Configurations/OrderConfigurations.cs`,
  migration `Phase37_OrderBatchKeys` (+ `IAppDbContext.OrderBatchKeys`). The same migration also adds
  `KitchenOrders.MergedFromOrderId int NULL` (used by Task 4) so 2B ships one migration.
- Modify: `src/HotelPOS.Application/Features/Orders/Commands/AppendOrderItems.cs:79` and `:117`; `src/HotelPOS.Domain/Orders/Order.cs:91-101`.
- Test: `tests/HotelPOS.Application.Tests/Orders/OrderTests.cs`

**Interfaces:**
- Produces: `public sealed class OrderBatchKey { public Guid IdempotencyKey { get; private set; } public int OrderId { get; private set; } public int BatchNumber { get; private set; } public DateTime CreatedAtUtc { get; private set; } }`
  — PK `IdempotencyKey`, index `OrderId`. Rows are never deleted (no retention).
- Migration backfills `INSERT INTO "OrderBatchKeys" SELECT "LastAppendKey", "Id", (SELECT max("BatchNumber") FROM "OrderItems" WHERE "OrderId"=o."Id"), now() FROM "Orders" o WHERE "LastAppendKey" IS NOT NULL`.
  Keep `LastAppendKey` column (compat) and keep writing it.

- [ ] **Step 1: Failing test** `AppendRetriedAfterALaterAppendCommitted_DoesNotCreateAThirdBatch`: append with key A, append
  with key B, append again with key A → items batches `1,2,3` only (one A batch, one B batch), stock deducted once per
  committed batch (assert `StockRemaining`), and exactly one `KitchenTicketCreated` per committed batch
  (`Realtime` recorder). Second test `AppendRetry_AfterIdempotencyRecordsArePurged_StillReturnsTheOrder` (delete all
  `IdempotencyRecords` rows between attempts).
- [ ] **Step 2:** FAIL (third batch created).
- [ ] **Step 3:** In the handler, before any mutation: `if (key is {} k && await _db.OrderBatchKeys.AnyAsync(x => x.IdempotencyKey == k && x.OrderId == order.Id, ct)) return current order DTO;`
  — if the key exists for a *different* order return `AppErrors.Conflict("Idempotency key reused")`. After creating the
  batch add the `OrderBatchKey` row in the same transaction (unique PK makes concurrent duplicates fail with 409).
- [ ] **Step 4:** PASS; run `--filter FullyQualifiedName~Orders` → PASS. Run `dotnet ef migrations script` sanity
  (or the existing migration test in Api.Tests) → PASS.
- [ ] **Step 5:** Commit `fix(orders): durable per-append idempotency keys (ORD-001)`.

### Task 4: Merge orders keeps kitchen state and refuses drafts (KIT-001, ORD-004, ORD-005, STK-003)

**Files:**
- Modify: `src/HotelPOS.Application/Features/Orders/Commands/MergeOrders.cs:88-118`
- Modify: `src/HotelPOS.Domain/Kitchen/KitchenOrder.cs` — add `ReassignOrder(Order target)`.
- Test: `tests/HotelPOS.Application.Tests/Orders/OrderTests.cs` (new region "Merge")

**Interfaces:**
- Produces: `KitchenOrder.ReassignOrder(Order target)` sets `OrderId` to target, keeps `TicketNumber`, `BatchNumber`,
  status, timestamps; records `MergedFromOrderId` (column created by Task 3's migration).
- Rule: source or target in `Draft` → `AppErrors.OrderLocked("Send or discard the draft before merging")`.
  Moved items keep their `BatchNumber` and `KitchenOrderId`; no stock call is made; source order is cancelled with
  reason "Merged into Order #N" **without** cancelling tickets.

- [ ] **Step 1: Failing tests:**
  `Merge_KeepsPreparingAndReadyTicketsLiveUnderTheTargetOrder` (source ticket Preparing → after merge same ticket id,
  status Preparing, `OrderId == target`), `Merge_DoesNotDeductStockAgain` (assert StockRemaining unchanged),
  `Merge_RefusesDraftSourceOrTarget`, `CancelItem_AfterMerge_Succeeds` (was 500 — KIT-001).
- [ ] **Step 2:** FAIL.
- [ ] **Step 3:** Implement: reject drafts; replace ticket-cancel loop with `ticket.ReassignOrder(target)`; recompute
  target via `KitchenSync.Recompute`; publish `KitchenTicketUpdated` for moved tickets after commit.
- [ ] **Step 4:** PASS; `--filter "FullyQualifiedName~Orders|FullyQualifiedName~Kitchen"` → PASS.
- [ ] **Step 5:** Commit `fix(orders): merging orders moves live kitchen tickets instead of cancelling them (KIT-001, ORD-004/005)`.

### Task 5: Never open another group's order from a multi-group table (FLR-001)

**Files:**
- Modify: `src/HotelPOS.Client.Shared/Pages/Waiter/TableDetailsPage.razor:~686` — auto-load `CurrentOrderId` only when
  the table detail has exactly one active order; otherwise show the existing chair/group picker with no order loaded.
- Modify: `src/HotelPOS.Desktop/Modules/Tables/TableDetailsViewModel.cs:207-209, 266-276` — same rule; when >1 active
  orders, show a list of groups (bill letter, chairs, order no, waiter) and require a selection before any order action.
- Server support (if `TableDetailDto` lacks it): add `ActiveOrders: IReadOnlyList<TableGroupSummaryDto>` with
  `{ int OrderId; int OrderNumber; string BillLetter; IReadOnlyList<string> ChairLabels; string? WaiterName; OrderStatus Status }`
  to `src/HotelPOS.Contracts/Floor/` and fill it in the table detail query (privacy-masked for waiters who don't own the
  order: OrderId null unless permitted — reuse the existing ChairPicker masking rule).
- Test: `tests/HotelPOS.Client.Tests/` (bUnit page test), `tests/HotelPOS.Desktop.Tests/` (ViewModel test),
  `tests/HotelPOS.Application.Tests/Floor/FloorTests.cs` (query fills ActiveOrders).

- [ ] **Step 1: Failing tests:** `TableDetails_WithTwoGroups_OpensNoOrderAndListsBothGroups` (Client),
  `TableDetailsViewModel_WithTwoGroups_RequiresGroupSelectionBeforeRequestBill` (Desktop),
  `GetTable_ReturnsEveryActiveGroup_WithMaskedIdsForOtherWaiters` (Application).
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS for the three projects.
- [ ] **Step 5:** Commit `fix(floor): a table with several groups never opens group A's order by default (FLR-001)`.

### Task 6: Uncertain sends are never destroyed by another builder (DRF-002)

**Files:**
- Modify: `src/HotelPOS.Client.Shared/Services/DraftStore.cs`, `src/HotelPOS.Desktop/Services/Orders/LocalDraftStore.cs`
- Modify: the Android/desktop order builders that call Save/Remove (6 call sites in Client.Shared; grep `Drafts.` and
  `LocalDraftStore` in Desktop).
- Test: `tests/HotelPOS.Client.Tests/`, `tests/HotelPOS.Desktop.Tests/`

**Interfaces:**
- Produces (both stores): `bool HasPendingSend(draft) => draft.PendingKey is not null`; `SaveAsync` and `RemoveAsync`
  refuse (return `false` / throw `InvalidOperationException` caught by the page) to overwrite or delete a slot whose
  stored draft has a `PendingKey`, unless called with `resolvedPendingKey == stored.PendingKey`.
  Builders opening a slot that holds a pending send show "A previous order for this table/takeaway is still being
  confirmed — Retry or Check status" and retry with the **same** key. (Full per-customer draft identity comes in
  Phase 6 / DRF-001.)

- Also fixes **RT-001 / ORD-002** (same failure family): the draft must persist everything that goes into the request
  body (`BillLetter`, `ChairIds`, `OrderType`, takeaway/delivery customer fields) so a retry sends a byte-identical body
  with the same key. Client rule: keep the key **only while the outcome is uncertain** (timeout, network error, 5xx);
  drop it on any definite answer (2xx, 4xx including 409 CONCURRENCY_CONFLICT); on 409 "key reused with a different
  body" do **not** clear the key — call `GET api/orders/by-key/{key}` (add if missing: returns the order created/appended
  with that key, from `Orders.IdempotencyKey` / `OrderBatchKeys`) and show the found order. Server: the idempotency
  middleware must not store 409 CONCURRENCY_CONFLICT responses for replay (`IdempotencyStore`), so a corrected retry
  can succeed.

- [ ] **Step 1: Failing tests:** `OpeningAnotherBuilderOnTheSameSlot_KeepsTheUncertainDraftAndItsKey` for each client;
  `RetryOfAnUncertainSend_ReusesThePendingKey`; `ReopenedBuilderRetry_SendsTheSameBodyIncludingBillLetterAndChairs`
  (Client); `ConcurrencyConflict_IsNotReplayedForTheSameKey` (Api.Tests idempotency);
  `LookupByKey_ReturnsTheOrderCreatedWithThatKey` (Application).
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS.
- [ ] **Step 5:** Commit `fix(drafts): an uncertain send's draft and key survive another builder (DRF-002)`.

### Task 7: Phase gate
- [ ] Build solution; run all five test projects one at a time (00 habits). Expected: baseline 1917 passed + new tests,
  0 failed. Save summaries to `evidence/p02b-tests.txt`.
- [ ] Update 03 (mark FLR-001, ORD-001, DRF-002, KIT-001, BIL-001/KIT-002, SHF-001/RPT-001 → Fixed with commit ids),
  28 (migration + DTO change), 31, 32, 39. Commit `docs: phase 2B P0 containment complete`.
