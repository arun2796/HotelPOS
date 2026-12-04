# Phase 6 — Additional Ordering, Drafts and Held Orders Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans. Checkbox steps. Update 31/32 after each task.

**Goal:** A customer group can add items many times (KOT #001, #002, #003 on one order) from any authorized device;
every customer/takeaway/delivery/append has its own isolated, user-scoped local draft; held server drafts can be
resumed on both clients; nothing is lost or duplicated (AO1–AO5, DR1–DR3).

**Architecture:** Local draft identity becomes a `DraftKey` record (user + kind + target) stored under a user-scoped
prefix, with a separate "pending send" record carrying the idempotency key and the exact request body. Server keeps
2B's `OrderBatchKeys`; adds `WithdrawBillRequest` and supplemental orders (`ParentOrderId`) for post-bill appends.
Design: 11 §4 + §6.

**Tech Stack:** .NET 10, Blazor (IBrowserStorage/Preferences), WPF (LocalDraftStore JSON files), EF Core.

**Spec:** 04 AO1–AO5, DR1–DR3, WT3; issues DRF-001/003–007, ORD-003/008/009/010, RT-002/010, SEC-004.

## Global Constraints
- Migration `Phase41_SupplementalOrders` (or next free): `Orders.ParentOrderId int NULL` FK Orders.
- Existing stored drafts (old key format `hotelpos.draft.<tableId>`) are migrated once on first load into the new
  format under the current user, marked `NeedsReview=true` (shown with "Recovered draft — check before sending").
- Same terms on both clients: "Add more items", "Held order", "Unsent draft", "Waiting for confirmation".
- ORD-007 (qty reduction / modifier / note amendments) is in Phase 8 (`AmendOrderItemCommand`), not here.

## Review Focus
1. Two takeaway customers at the counter, two builders → two drafts, neither restores the other's items (Task 1).
2. Waiter A signs out, waiter B signs in on the same phone → A's drafts invisible (Task 1).
3. Table T01 freed and re-seated → previous party's draft is not offered to the new group (Task 2).
4. Waiter adds items while cashier has the bill requested → append refused with "Withdraw bill request first", cart kept (Task 4).
5. Hold then Send on Android → two different keys; Send never replays the Hold response (Task 3).

---

### Task 1: Draft identity and user scoping (DRF-001, DRF-004, DRF-007, RT-010)

**Files:** `src/HotelPOS.Client.Shared/Services/DraftStore.cs`, `src/HotelPOS.Desktop/Services/Orders/LocalDraftStore.cs`,
shared model in `src/HotelPOS.Contracts/Drafts/DraftKey.cs` (Contracts is referenced by both clients), all call sites.

**Interfaces:**
```csharp
public enum DraftKind { DineInNew = 1, DineInAppend = 2, Takeaway = 3, Delivery = 4 }
public sealed record DraftKey(int UserId, DraftKind Kind, int? TableId, int? TableGroupId, string? BillLetter, int? OrderId, Guid LocalId)
{ public string StorageId => $"{UserId}.{Kind}.{TableId}.{BillLetter}.{OrderId}.{LocalId:N}"; }
// Draft payload adds: OrderType, BillLetter, ChairIds, CustomerName, CustomerPhone, DeliveryAddress, TableOccupancyStamp (Task 2), NeedsReview
// Store API (both clients):
ValueTask<IReadOnlyList<DraftSummary>> ListAsync(int userId);
ValueTask<Draft?> LoadAsync(DraftKey key);  ValueTask SaveAsync(Draft draft);  ValueTask<bool> RemoveAsync(DraftKey key, Guid? resolvedPendingKey = null);
ValueTask ClearUserAsync(int userId);   // called on sign-out only for drafts with no pending send
```
Takeaway/Delivery get a new `LocalId` per "New takeaway" tap; DineInAppend keyed by `OrderId`; DineInNew by
`TableId + BillLetter` (or group). Sign-out hides drafts (key prefix by user); drafts with a pending send are kept and
shown to the same user next sign-in.
- [ ] Step 1: Failing tests (Client + Desktop): `TwoTakeawayBuilders_KeepSeparateDrafts`, `TwoBillLettersSameTable_KeepSeparateDrafts`,
  `AppendDraftsForTwoOrders_DoNotOverwriteEachOther`, `OtherUsersDrafts_AreNotListed`, `LegacyDraft_IsMigratedAsNeedsReview`.
- [ ] Step 2–4 FAIL → implement → PASS. Step 5: commit `feat(drafts): per-customer, per-user draft identity (DRF-001/004/007)`.

### Task 2: Stale drafts never reach a new party (DRF-005)

**Interfaces:** `TableDto.OccupancyStamp` (string; changes whenever the set of active orders on the table changes —
e.g. `max(OrderChairs.AssignedAtUtc)` + active order ids hash, computed in the floor query). Drafts store the stamp they
were created under; opening a DineInNew draft whose stamp differs → show "This draft was for a previous party —
Discard / Start new with these items".
- [ ] Failing test `DraftFromPreviousParty_IsNotAutoRestored` (Client + Desktop) → implement → PASS → commit.

### Task 3: Pending sends are first-class (DRF-006, RT-002, ORD-009, ORD-010)

- Separate keys for Hold and Send (RT-002). Draft list shows status: Unsent / Waiting for confirmation (pending key) /
  Failed (definite 4xx with message). "Waiting for confirmation" offers Retry (same key, same body) and Check status
  (`GET api/orders/by-key/{key}` from 2B).
- `/orders/{id}/submit` gets `[Idempotent]` (ORD-009).
- Append conflict (409) returns `AppendConflictDto { OrderRowVersion, Reason, CurrentItemsCount }`; client keeps the
  cart and offers "Review & resend" (ORD-010).
- [ ] Failing tests: `HoldThenSend_UseDifferentKeys`, `PendingDraft_ShowsWaitingForConfirmation`, `SubmitRetry_IsIdempotent`
  (Api.Tests), `AppendConflict_KeepsCart` → implement → PASS → commit.

### Task 4: Append rules by order state (AO3, ORD-008, SEC-004)

**Files:** `AppendOrderItems.cs` state guard; new `WithdrawBillRequestCommand(int OrderId, string Reason, string RowVersion)`
(`POST api/orders/{id}/withdraw-bill`, perm `bills.reopen` or the owning waiter before cashier claim; voids the Open
pre-payment bill, chairs back to Occupied, event `BillUpdated`); `CreateSupplementalOrderCommand(int ParentOrderId, AppendOrderItemsRequest Input)`
for Paid/partially-paid parents (new order, same table/group/chairs, `ParentOrderId` set, bill letter same + suffix
display "A+"). Edit-lock/ownership check moved into `OrderSteps.LoadForChangeAsync` so **every** mutation honours it (SEC-004).

| Order state | Add more items |
|---|---|
| Draft | edit draft directly (ReplaceOrderItems) |
| Submitted, Accepted, Preparing, Ready, Served | Append → new batch + KOT |
| BillRequested (bill Open, unclaimed or claimed) | refused `WITHDRAW_BILL_FIRST`; Withdraw (reason) then append |
| Billed (invoice finalized, unpaid) | refused `INVOICE_FINALIZED`; manager Reopen (existing, reason required) then append |
| Partially paid / Paid | refused `ORDER_PAID`; offer Supplemental order |

- [ ] Failing tests: `AppendWhileBillRequested_IsRefusedWithWithdrawHint`, `WithdrawThenAppend_CreatesNextBatch`,
  `AppendAfterPayment_CreatesSupplementalOrderNotAChangeToThePaidBill`, `EditLockHeldByA_BlocksBsCancelItem`.
- [ ] Implement → PASS → commit `feat(orders): append rules per state, withdraw bill, supplemental orders (ORD-008, SEC-004)`.

### Task 5: Held orders on Android + desktop (DRF-003, ORD-003)

- Android builder for a server Draft order uses `ReplaceOrderItems` + `SubmitOrder`, never Append. Waiter home lists
  "Held orders" (server Drafts owned by me; manager sees all) with Resume. Locking chairs creates a server draft;
  sending it later submits that draft.
- [ ] Failing tests (Client bUnit): `ResumeHeldOrder_SendsViaSubmit`, `LockChairsThenSend_SubmitsTheDraft` → implement → PASS → commit.

### Task 6: Ordering workspace shows existing vs new (AO2, AO1)

- Both builders in append mode: header (table/group · bill letter · chairs · order no · waiter); "Already ordered"
  section grouped by KOT batch (read-only, with ticket status chip); "New items" cart; totals: existing subtotal,
  new subtotal, combined estimate (server-computed estimate via `GET api/orders/{id}` totals + local new subtotal,
  labelled "estimate").
- [ ] Failing tests: `AppendMode_ShowsExistingBatchesReadOnly_AndNewItemsEditable` (Client + Desktop VM),
  Application `ThreeAppends_ProduceKot001_002_003_AndOneOutstandingBill` (the spec's Idli/Dosa/Coffee example,
  asserting stock deducted per batch only) → implement → PASS → commit.

### Task 7: Concurrency matrix (AO4)
- [ ] Application tests: `WaiterAndCashierAppendConcurrently_BothBatchesLand_NoDuplicateKot`,
  `TransferredGroup_NewWaiterCanAppend_OldWaiterCannot`, `ManagerOverrideAppend_IsAudited`. Fix what fails; commit.

### Task 8: Phase gate
- [ ] Build; 5 test projects; scenario rows S-ORD-01..17 in 08 linked; update 03/11/12/28/31/32/39; commit.
