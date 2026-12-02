# 11 — Additional ordering, idempotency, amendments, drafts and held orders

Read-only source audit, 2026-12-02, branch `feature/enterprise-restaurant-pos-final` (HEAD 6e770eb). Paths are relative to
`Restaurant_Pos/src/` unless they start with `tests/` or `docs/`. Nothing was built or run; every finding below was read in
source. Items marked UNCONFIRMED are suspicions that need a test to settle. This file also holds the content of 12 (see
section 6, "Drafts and held orders").

---

## 1. Current implementation

### 1.1 Order state machine
- `OrderStatus` = Draft, Submitted, Accepted, Preparing, Ready, Served, BillRequested, Billed, Paid, Completed, Cancelled
  (`HotelPOS.Contracts/Enums/OrderStatus.cs:3-16`). There is no `PartiallyReady`. Partial readiness exists only per ticket,
  and the order status is derived from the tickets (`Order.ApplyKitchenStatus`, `HotelPOS.Domain/Orders/Order.cs:280-290`).
- Kitchen band = Submitted, Accepted, Preparing, Ready, Served (`HotelPOS.Domain/Orders/OrderStateMachine.cs:7-12`). Inside
  the band the status can move both ways (`:26-30`). The other transitions are listed at `:32-41`.
- Cancel permission (`OrderStateMachine.cs:44-51`): Draft, Submitted and Accepted can be cancelled by the owner or a
  manager. Preparing and Ready need a manager and a reason. Any other status cannot be cancelled.
- `OrderItemStatus` = Draft, Sent, Cancelled (`HotelPOS.Contracts/Enums/OrderItemStatus.cs`). Each line has a `BatchNumber`
  (`OrderItem.cs:88`, assigned through `AssignToBatch` at `:105-109`).
- Snapshot: name, unit price (portion price plus packaging), tax id and rate, station, modifier names and prices, and the
  portion name, quantity and unit are copied when the line is created (`OrderItem.cs:7-8, 17-51`;
  `Features/Orders/OrderItemFactory.cs:137-159`). Later menu edits do not change committed lines.

### 1.2 Create, submit and append
| Step | Where | What happens |
|---|---|---|
| Create (draft or submit) | `Features/Orders/Commands/CreateOrder.cs:94-306` (handler) | Checks the durable key `Orders.IdempotencyKey` first (`:100-107`). Reserves stock only when `Submit` (`:201-208`). Then `ReplaceDraftItems`, `LinkPending`, `RecordCreationKey`, `Submit` (`:217-223`). Batch-1 tickets are created after the first save (`:283-291`). |
| Submit a held draft | `SubmitOrder.cs:82-140` | Refused unless the order is Draft (`:91-94`). Checks the portions are still on sale (`:103`), then `ReserveAsync(order.Items)` (`:109`), `Submit` and batch-1 tickets (`:115-122`). No `[Idempotent]` (`HotelPOS.Api/Controllers/OrdersController.cs:58-62`). A repeat is answered with "already sent" plus the order detail, and the desktop treats that as success (`HotelPOS.Desktop/Modules/Orders/OrderBuilderViewModel.cs:873-878`). |
| Edit a held draft | `ReplaceOrderItems.cs:43-71` | Checks RowVersion (`:52`), Draft only (`:57`), then replaces all lines. No stock change. |
| Append (KOT#2, #3, …) | `AppendOrderItems.cs:68-135` | (1) `LoadForChangeAsync` checks ownership or edit-any (`OrderSteps.cs:44-55`). (2) If `order.WasAppendedWith(key)` it returns the order (`:77-82`). (3) A 5-minute edit lock held by another user blocks (`:84-91`). (4) Draft is refused with "change its items instead" (`:93-96`). (5) Outside the kitchen band it returns OrderLocked (`:98-101`). (6) `ReserveAsync` on the new lines only (`:110`). (7) `AppendBatch`: batch = `CurrentBatch+1`, lines marked Sent (`Order.cs:256-278`). (8) `RecordAppendKey` overwrites the single `LastAppendKey` (`:117`; `Order.cs:91, 97-103`). (9) Tickets are made for that batch only (`:119-121`). |
| KOT number | `Features/Kitchen/KitchenSync.cs:166-198` | `"{OrderNumber}-{batch}"`, plus a station code when there is more than one station and a seat group when there is more than one group. Unique index on `TicketNumber` (`HotelPOS.Infrastructure/Persistence/Configurations/KitchenConfigurations.cs:16`). |
| Concurrency | `Order.RowVersion` `IsRowVersion()` (`OrderConfigurations.cs:35`) | Two appends at once both compute the same batch. The loser fails on RowVersion or on the unique ticket number and gets 409 CONCURRENCY_CONFLICT (`OrderSteps.cs:60-90`). The whole transaction rolls back, stock UPDATEs included (`Common/Behaviors/TransactionBehavior.cs:32-56`). This prevents duplicate KOTs. |
| Joined tables | `Domain/Floor/Table.cs:83-91, 126-144` | A secondary table cannot take orders. The Android table page offers "Open primary" (`HotelPOS.Client.Shared/Pages/Waiter/TableDetailsPage.razor:589, 803`), so appends go to the primary order. |
| Bill requested / billed | `Order.cs:292-307, 320-329`; `Features/Billing/Commands/ReopenBill.cs:82-114` | An append is refused once the bill is requested. Reopening is a Billing permission, and a finalized invoice needs manager approval (`:82-89`). Reopen is refused if any part bill has a payment (`:97-100`). |

### 1.3 Idempotency, two layers
1. **HTTP layer**: `HotelPOS.Api/Common/IdempotencyMiddleware.cs`, on `[Idempotent]` actions only: Create, Append,
   RequestBill and table-order create (`OrdersController.cs:24,65,133`; `FloorControllers.cs:129`). The key is required
   (`:36-41`). The hash covers route and canonical body (`:43-44, 95-131`). Every response below 500 is stored, 4xx
   included (`:83-90`). Exceptions and 5xx release the key (`:72-77, 87-90`).
   Store: `HotelPOS.Infrastructure/Services/IdempotencyStore.cs`. `KeyLifetime = 48 h` (`:14`). `StaleAfter = 2 min`
   (`:17`): an InProgress row older than that is taken over and **re-executed** (`:56-64`). Expired rows are deleted every
   hour (`:86-92, 97`). A different user, route or body on the same key gives KeyReused (`:46-49`).
2. **Domain layer** for the case where the commit succeeded but the response was lost:
   - Create: `Order.IdempotencyKey`, unique filtered index (`OrderConfigurations.cs:27`). Durable for ever, good.
   - Append: one column, `Order.LastAppendKey` (`Order.cs:91`). It remembers **only the latest append**.
3. Client: `HotelPOS.Client.Shared/Services/IdempotentSender.cs:31-46` retries with the same key on transient results
   (no answer, 5xx, RequestInProgress; `ApiResult.cs:25-26`). The desktop's `OrderSubmitter`/`HandleOutcomeAsync` clears
   the key on any definite refusal (`OrderBuilderViewModel.cs:914-916`). Android keeps the key on 409
   CONCURRENCY_CONFLICT (`Pages/Waiter/OrderBuilderPage.razor:861-868`).

### 1.4 Amendments after submit
- Cancel one line: `CancelOrderItem.cs:69-142`. Whole line only, no quantity reduction. Permission depends on the ticket
  state (`:94-122`). Stock is restored (`:125`). The original ticket is changed in place (`KitchenOrder.CancelItem`,
  `Domain/Kitchen/KitchenOrder.cs:142`). No separate cancellation ticket is created.
- Cancel the order: `CancelOrder.cs:73-143`. Open tickets are cancelled (`:115-119`) and every Sent line's stock is
  restored (`:122`).
- Reprint: `Features/Print/Commands/RecordReprint.cs` plus `ReserveCopy.cs`. These are audited, do not touch stock and do
  not create tickets. The KOT document carries `IsAddition` for batch > 1 and a per-line `IsCancelled`
  (`Features/Print/PrintDocuments.cs:137,162`).
- Auto-print: `HotelPOS.Desktop/Services/Printing/DocumentPrinter.cs:246-290`. It listens to `KitchenTicketCreated` only
  (`:262`).
- There is no command to correct a modifier or note, or to reduce a quantity, after submit.

---

## 2. Requirement coverage

| # | Requirement | Status | Evidence |
|---|---|---|---|
| 1.1 | Repeat order → KOT#002 with only the new items, same order, one bill | Implemented | `AppendOrderItems.cs:116-121`, `KitchenSync.cs:168,177`; `RequestBill.cs:107` bills all `ActiveItems` |
| 1.2 | Earlier items unchanged; stock only for the new quantity | Implemented | `AppendBatch` adds lines only (`Order.cs:270-275`); `ReserveAsync(items.Value)` (`AppendOrderItems.cs:110`); test `StockRulesTests.AppendingItems_TakesStockOnlyForTheNewQuantity` |
| 1.3 | Works across joined tables | Partial | Only by routing to the primary (`TableDetailsPage.razor:589,803`). No server-side redirect from the secondary table id |
| 1.4 | Append allowed in Submitted…Served; Draft edited directly | Implemented on the server; **Wrong on Android** | Server `Order.cs:258-263`; Android routes server drafts into append mode → ORD-003 |
| 1.5 | Bill requested but unpaid → authorized withdraw or reopen first | Partial | `ReopenBill` needs `BillingOperate` (`ReopenBill.cs:25`). A waiter gets "can no longer take items" with no path (`AppendOrderItems.cs:98-101`) |
| 1.6 | Finalized invoice → correction policy | Partial | Reopen with approval cancels the invoice (`ReopenBill.cs:82-89,121`). No credit-note or supplemental flow in this area |
| 1.7 | Partly or fully paid → supplemental bill, never silent change | Missing | Reopen refused when `PaidAmount > 0` (`ReopenBill.cs:97-100`). No supplemental-bill entity (ORD-008) |
| 1.8 | Multiple staff, no lost updates, no duplicate KOTs | Partial | RowVersion plus unique ticket number give no duplicates. Android 409 loop (ORD-002). Merge breaks this (ORD-004/005) |
| 2 | Durable idempotency A→B→retry A | **Wrong** | The single `LastAppendKey` plus the 2-minute stale takeover lets A run again (ORD-001) |
| 2b | Retention | 48 h at the HTTP layer; Create durable for ever; Append only the last key | `IdempotencyStore.cs:14`, `Order.cs:87,91` |
| 4.1 | Additional KOT | Implemented | see 1.1 |
| 4.2 | Cancellation KOT (separate, printed) | Partial | KDS update only. Original ticket mutated in place. No auto-print (ORD-006) |
| 4.3 | Quantity reduction | Missing | Whole line only (`OrderItem.CancelSent`, `OrderItem.cs:113-121`) (ORD-007) |
| 4.4 | Modifier or note correction | Missing | No command (ORD-007) |
| 4.5 | Reprint does not re-prepare | Implemented | `RecordReprint`/`ReserveCopy` create no tickets |
| 4.6 | Printer retry | Partial | Auto-print fires on the realtime event only. A terminal that is offline at that moment gets no catch-up in `KotAutoPrinter` (UNCONFIRMED whether another component catches up) |
| 4.7 | Original tickets immutable | Wrong | `KitchenOrder.CancelItem/Cancel` mutate them (`KitchenOrder.cs:126,142`). Merge cancels them (ORD-005) |
| 4.8 | Same identifiers across KDS, KOT, waiter, cashier and reports | Partial | `OrderNumber-batch` is consistent until a merge or split rewrites `BatchNumber` (`Order.cs:137-141`) (ORD-005) |
| D | Drafts (see §6) | Partial or Wrong | DRF-001…DRF-007 |

---

## 3. Issues

### ORD-001 — An append retried after a later append runs twice (single `LastAppendKey`) — **P0**
- **Evidence:** `HotelPOS.Domain/Orders/Order.cs:91,95,97-103`; `AppendOrderItems.cs:79-82,117`;
  `IdempotencyStore.cs:17,56-64` (takeover after 2 min re-executes); `:14,86-92` (48 h expiry);
  `IdempotencyMiddleware.cs:65-93` (`CompleteAsync` runs after the commit, outside the transaction).
- **Reproduction:** (1) Waiter sends append A (key Ka) on order #101. The API commits, then the process dies before
  `CompleteAsync`, so the record stays `InProgress`. (2) After restart, a second device sends append B (key Kb), which
  commits, so `LastAppendKey = Kb`. (3) More than 2 minutes later the first phone retries Ka. `BeginAsync` sees a stale
  InProgress row and returns Started. The handler checks `WasAppendedWith(Ka)`, which is false, and appends A again:
  duplicate KOT, duplicate lines on the bill, stock deducted twice. The same thing happens without a crash if the retry
  comes after the 48 h expiry, for example from a draft whose `PendingKey` survived on the phone.
- **Root cause:** domain-level dedupe for appends keeps one key per order instead of one row per key. The HTTP record is
  not written in the business transaction.
- **Proposed fix:** new table `OrderBatchKeys (OrderId int FK, BatchNumber int, IdempotencyKey uuid, CreatedAt timestamptz,
  PRIMARY KEY (IdempotencyKey))` with a unique index on `(OrderId, BatchNumber)`. Insert it in the append transaction.
  Replace `WasAppendedWith` with `await _db.OrderBatchKeys.AnyAsync(k => k.IdempotencyKey == key)`. Back-fill from
  `LastAppendKey` (the batch number is unknown, so use `CurrentBatch`). Keep the column for one release. Optional: also
  stamp `KitchenOrders.IdempotencyKey`.
- **Verification:** `tests/HotelPOS.Application.Tests/Orders/OrderTests.cs`, add
  `AppendA_ThenAppendB_ThenRetryA_WithStaleRecord_DoesNotDuplicateBatchOrStock`. Delete the `IdempotencyRecords` row
  between calls to simulate the crash or expiry, then assert 2 batches, one ledger row per batch and the KOT count.

### ORD-002 — Android keeps the key after 409 CONCURRENCY_CONFLICT, and the server replays the stored 409 for ever — **P1**
- **Evidence:** `Pages/Waiter/OrderBuilderPage.razor:861-868` keeps `_pendingKey`. `IdempotencyMiddleware.cs:83-86`
  stores every response below 500. `IdempotencyStore.cs:51-54` replays it. `AppErrors.Concurrency` → 409
  (`Common/Results/AppErrors.cs:36-37`; `HotelPOS.Api/Common/ErrorStatusCodes.cs:21`).
- **Reproduction:** two phones append to #101 at the same moment. The loser gets 409, which is stored under its key. The
  waiter taps "Place order" again with the same cart and gets the same 409, replayed (header `Idempotent-Replayed`), for
  48 h. Editing the cart changes the hash, gives `IDEMPOTENCY_KEY_REUSED` once, and only then a new key is made.
- **Root cause:** the client rule "keep the key on conflict" contradicts the server rule "store 4xx".
- **Proposed fix (minimal):** on Android, set `_pendingKey = null` on `IsConflict`, as the desktop already does
  (`OrderBuilderViewModel.cs:914-916`). Server option: do not store 409 CONCURRENCY_CONFLICT in `CompleteAsync`; call
  `AbandonAsync` instead.
- **Verification:** `tests/HotelPOS.Client.Tests/WaiterScreensTests.cs`,
  `AppendConflict_ThenResend_UsesANewKey_AndSucceeds`. API test `OrdersApiTests.Append_409_IsNotReplayedOnRetry`.

### ORD-003 — Android sends server drafts (locked chairs, bill letter, held order) through Append, and the server refuses them — **P1**
- **Evidence:** `TableDetailsPage.razor:503-517` creates a `Submit = false` order, then navigates to
  `tables/{id}/order/{created.Id}/add`. `:531-536` does the same for an open bill letter. In `OrderBuilderPage.razor:373-374`,
  `IsAppend = EffectiveOrderId is not null`, and `:829-830` calls `AppendItemsAsync`. The server answers "The order is still
  a draft" (`AppendOrderItems.cs:93-96`). `WaiterApi.SubmitOrderAsync` (`Services/WaiterApi.cs:115-116`) has no caller.
  There is no ReplaceItems client. Held "Resume" only opens the table or order page (`MyOrdersPage.razor:275-287`), and
  `ShowAddItems` excludes Draft (`TableDetailsPage.razor:590`).
- **Reproduction:** Android → table with chairs → lock chairs 1-2 as Bill A → add Idli×4 → Place order → error toast.
  The key is cleared and nothing reaches the kitchen. A held order (Save draft) can never be sent from Android.
- **Root cause:** the Android builder has only two modes, create and append. The desktop has a third, `EditDraft`
  (`OrderBuilderViewModel.cs:859-879`).
- **Proposed fix:** add `EditDraft` to `OrderBuilderPage`: when the loaded order `Status == Draft`, send
  `PUT api/orders/{id}/items` with RowVersion, then `POST api/orders/{id}/submit`. Mark `/submit` `[Idempotent]`, or
  treat "already sent" with `Data.Status != Draft` as success, as the desktop does.
- **Verification:** `tests/HotelPOS.Client.Tests/WaiterScreensTests.cs`,
  `LockChairs_ThenAddItems_SubmitsTheDraft_NotAppend`. `tests/HotelPOS.Api.Tests/TableBillLetterChairSeatingTests.cs`,
  extend with items plus submit after the lock.

### ORD-004 — Merge accepts Draft orders: lines are later sent and deducted twice, or billed without a KOT — **P1**
- **Evidence:** `MergeOrders.cs:83-91` refuses only terminal, Paid, BillRequested or Billed, so Draft is allowed on both
  sides. `Order.AbsorbItem` keeps the line's status and rewrites `BatchNumber` (`Order.cs:137-141`). `SubmitOrder.cs:109`
  reserves `order.Items` (every line that is not cancelled). `TicketFactory` takes every Sent line of batch 1
  (`KitchenSync.cs:168`). `RequestBill.cs:107` bills `ActiveItems`, which includes Draft lines.
- **Reproduction A:** order #101 is submitted (Idli×4 reserved, KOT 101-1). Held draft #105 is at the same table. Merge
  #101 into #105, then submit #105. Idli×4 is reserved again (two ledger rows) and printed again on 105-1.
- **Reproduction B:** merge held draft #105 (Coffee×2, status Draft) into submitted #101, then request the bill. Coffee×2
  is billed, has no KOT and no stock deduction.
- **Root cause:** merge ignores line status and order status compatibility.
- **Proposed fix:** in `MergeOrdersHandler`, refuse a Draft source or target (`AppErrors.InvalidState("Send or discard
  the held order before merging")`). Or, minimally, when the target is Draft and the source is not, refuse. Domain guard in
  `Order.AbsorbItem`: throw if `item.Status == Draft && Status != Draft` or `item.Status == Sent && Status == Draft`.
- **Verification:** `tests/HotelPOS.Application.Tests/Orders/OrderTests.cs`,
  `Merge_SubmittedIntoDraft_IsRefused` and `Merge_DraftIntoSubmitted_IsRefused`. Assert the ledger row count is
  unchanged.

### ORD-005 — Merge cancels the source's open kitchen tickets without re-issuing them, and rewrites batch numbers — **P1**
- **Evidence:** `MergeOrders.cs:110-117` sets `ticket.Cancel` on every open source ticket. No `TicketFactory` call and no
  kitchen publish (`:162-178`). `AbsorbItem` reassigns `BatchNumber` (`Order.cs:139`). The target's kitchen status is not
  recomputed.
- **Reproduction:** #102 has Dosa×2 Preparing at T5 and #101 is at T4. Merge #102 into #101. The Dosa ticket shows
  Cancelled (after the next KDS reload), the dosas stay on #101's bill, and the waiter view shows them under #101's batch
  N while the printed KOT says 102-1.
- **Root cause:** the merge treats tickets as disposable.
- **Proposed fix:** do not cancel tickets. Add `KitchenOrder.OrderId` re-pointing: a new method
  `KitchenOrder.Reassign(int targetOrderId, string? note)` that keeps `TicketNumber`. Keep `OrderItem.BatchNumber`
  unchanged on absorb by adding `OrderItem.SourceOrderNumber int?` for display. Call `_kitchen.Recompute` and
  `PublishAsync` for the target.
- **Verification:** `tests/HotelPOS.Application.Tests/Kitchen/KitchenTests.cs`,
  `Merge_KeepsOpenTicketsAlive_AndKeepsTheirNumbers`.

### ORD-006 — Item or order cancellation never prints a cancellation slip, and the original ticket is mutated — **P1** (kitchens that use printers only)
- **Evidence:** `DocumentPrinter.cs:262,279-289` (auto-print on `KitchenTicketCreated` only). `CancelOrderItem.cs:127`
  and `CancelOrder.cs:115-119` mutate the existing `KitchenOrder` (`Domain/Kitchen/KitchenOrder.cs:126,142`).
- **Reproduction:** a kitchen with a printer and no KDS. The waiter cancels Dosa×2 from KOT 101-2. Nothing prints, and
  the cook makes the dosas.
- **Root cause:** cancellation is modelled as a state change of the original ticket, not as a new document.
- **Proposed fix:** new entity `KitchenVoidTicket (Id, KitchenOrderId FK, OrderId, TicketNumber = "{orig}-X{n}",
  StationId, Lines jsonb or child table, Reason, CreatedBy, CreatedAt)`. Add a `HubEvents.KitchenTicketVoided` event, a
  `PrintDocumentType.KotVoid` document, and a `KotAutoPrinter` subscription. The original stays as printed; KDS still
  strikes the line.
- **Verification:** `tests/HotelPOS.Application.Tests/Kitchen/KitchenTests.cs`,
  `CancelItem_CreatesAVoidTicket_WithItsOwnNumber`. `tests/HotelPOS.Desktop.Tests` `KotAutoPrinter_PrintsVoidTickets`.

### ORD-007 — No quantity reduction or modifier/note correction after submit — **P2**
- **Evidence:** the only post-submit line command is `CancelOrderItemCommand` (`OrdersController.cs:77-81`;
  `OrderItem.CancelSent`, `OrderItem.cs:113-121`). The line quantity is immutable (private set, no mutator).
- **Reproduction:** Idli×4 sent and the guest wants 3. Today: cancel the whole line, which restores 4, then append Idli×3
  as KOT#003. The kitchen sees "cancel 4, make 3", and that costs a manager approval if it is Preparing.
- **Proposed fix:** `ReduceOrderItemQuantityCommand(int OrderId, int ItemId, int NewQuantity, string Reason,
  ManagerApprovalDto? Approval)`. It splits the line: the original line is reduced, and a cancelled child line records
  `Quantity = old - new`. That needs `OrderItem.ParentItemId int?`, plus a void ticket (ORD-006) and stock disposition
  (STK-002). A note or modifier correction = cancel plus re-add (keep it).
- **Verification:** `tests/HotelPOS.Application.Tests/Orders/OrderTests.cs`,
  `ReduceQuantity_PrintsVoidForTheDifference_AndReleasesOnlyThat`.

### ORD-008 — No supplemental bill or withdraw path for an append after the bill is requested or paid — **P2**
- **Evidence:** `AppendOrderItems.cs:98-101`; `ReopenBill.cs:25` (BillingOperate) and `:97-100` (refused when paid).
- **Reproduction:** after the bill is requested, the guest orders Coffee×2. The waiter gets "Order #101 is BillRequested
  and can no longer take items". After payment, nothing can be added to that group: a new order is needed, and it is not
  linked.
- **Proposed fix:** (a) `WithdrawBillRequestCommand(int OrderId, string Reason)`, allowed for the order owner while
  `Bill.Status == Open && PaidAmount == 0`. It is `ReopenFromBill` without invoice cancellation. (b) For a paid order:
  `Order.ParentOrderId int?` (supplemental order), created by `CreateOrder` with `ParentOrderId`, billed separately and
  linked in reports.
- **Verification:** `tests/HotelPOS.Application.Tests/Billing/BillingTests.cs`,
  `WithdrawBill_ThenAppend_ThenRebill_TotalsIncludeCoffee`.

### ORD-009 — `/orders/{id}/submit` is not `[Idempotent]` — **P3**
- **Evidence:** `OrdersController.cs:58-62`. It is safe because of the Draft guard (`SubmitOrder.cs:91-94`), but a
  retried client receives an error envelope.
- **Proposed fix:** add `[Idempotent]` and the `RequestIdempotencyKey` pass-through. Needed by the ORD-003 fix.
- **Verification:** `OrdersApiTests.Submit_RetriedWithSameKey_ReplaysSuccess`.

### ORD-010 — Append loser gets a generic conflict, and the cart must be resent by hand — **P3**
- **Evidence:** `OrderSteps.cs:66-83`. It is safe, but two waiters adding at the same second always fail one. A server
  retry is possible because append is additive.
- **Proposed fix:** in `AppendOrderItemsHandler`, on a unique-ticket or RowVersion conflict, reload and retry once
  inside a new transaction (only when the request has a key).
- **Verification:** `tests/HotelPOS.Api.Tests/StockRaceApiTests.cs`-style `TwoWaitersAppendAtOnce_BothBatchesLand`.

---

## 4. Proposed design (minimal, backward compatible)

```csharp
// Domain
public sealed class OrderBatchKey { public Guid IdempotencyKey; public int OrderId; public int BatchNumber; public DateTime CreatedAt; }
public sealed class KitchenVoidTicket : BaseEntity { int KitchenOrderId; int OrderId; string TicketNumber; int StationId; string Reason; List<KitchenVoidLine> Lines; }
public sealed class KitchenVoidLine { int OrderItemId; string ItemName; int Quantity; }
// Order
public int? ParentOrderId { get; private set; }               // supplemental order after payment
// OrderItem
public int? ParentItemId { get; private set; }                // quantity-reduction split
// Commands
record ReduceOrderItemQuantityCommand(int OrderId, int ItemId, int NewQuantity, string Reason, ManagerApprovalDto? Approval, StockDisposition? Disposition);
record WithdrawBillRequestCommand(int OrderId, string Reason, byte[] RowVersion);
```
Migration `Phase28_OrderBatchKeys`: create `OrderBatchKeys`; insert `(LastAppendKey, Id, max(BatchNumber))` for rows where
`LastAppendKey IS NOT NULL`; create `KitchenVoidTickets` and `KitchenVoidLines`; add nullable `Orders.ParentOrderId` and
`OrderItems.ParentItemId`. All nullable or new, so old clients keep working.

## 5. Existing tests and gaps
| Test | Covers |
|---|---|
| `tests/HotelPOS.Application.Tests/Orders/OrderTests.cs:141` `CreateOrder_RepeatedWithTheSameRequestKey_…` | Durable create key |
| `OrderTests.cs:162` `AppendItems_RepeatedWithTheSameRequestKey_DoesNotSendASecondBatch` | Same key back to back only, **not A-B-A** |
| `OrderTests.cs:181` `Append_CreatesTheNextBatch_ButNotOnceABillWasRequested` | Bill-requested block |
| `OrderTests.cs:217` `AppendItems_WithPerItemOrderType_CreatesSequentialKot…` | KOT sequence |
| `OrderTests.cs:301,321` `IdempotencyStore_…` | Replay, KeyReused, stale takeover (but not the duplicate that the takeover causes) |
| `tests/HotelPOS.Api.Tests/OrdersApiTests.cs:49,87` | Event fan-out, create retry |
| `tests/HotelPOS.Desktop.Tests/Orders/OrderBuilderTests.cs:162,182,220` | Desktop key reuse, unconfirmed send, rejected append |

Gaps: A-B-A append, Android conflict resend, Android lock-chairs → items → submit, merge with Draft or open tickets,
cancellation printing, quantity reduction, append on a joined secondary table id, two concurrent appends with both
eventually landing.

---

## 6. Drafts and held orders (content of 12)

### 6.1 Current implementation
| Aspect | Android/shared (`HotelPOS.Client.Shared`) | Desktop (`HotelPOS.Desktop`) |
|---|---|---|
| Store | `Services/DraftStore.cs`, browser storage key `"hotelpos.draft.{tableId}"` (`:67,75-97`) | `Services/Orders/LocalDraftStore.cs`, file `{UserRoot}/{Profile}/drafts/table-{tableId}.json` (`:74,117`; `Services/Configuration/AppPaths.cs:31`) |
| Key | `DraftKey = TableId ?? (Delivery ? -2 : -1)` (`Pages/Waiter/OrderBuilderPage.razor:412`) | same expression (`OrderBuilderViewModel.cs:892,1011,1097`) |
| Record | `WebDraft{TableId, OrderId, Guests, Notes, Lines, PendingKey, SavedAtUtc}` (`DraftStore.cs:46-63`) | `LocalDraft{TableId, TableCode, Mode, OrderId, OrderNumber, GuestCount, Notes, PendingKey, Lines, SavedAtUtc}` (`LocalDraftStore.cs:39-54`) |
| Restore rule | only when `draft.OrderId == OrderId` (route) (`OrderBuilderPage.razor:487-493`) | only when `Mode` and `OrderId` match (`OrderBuilderViewModel.cs:1012-1013`) |
| Persist | every cart change. An empty cart with no key **deletes the slot** (`:732-734`) | every cart change, including right after restore. Empty cart with no key deletes the slot (`:1068,1095-1120`) |
| Server-held | "Save draft" → `CreateOrder(Submit = false)` → My orders → Held (`:751-787`) | `EditDraft` mode, ReplaceItems plus Submit (`:859-879`) |
| User scope | none. Sign-out clears tokens only (`Services/WebAuthState.cs:130-138`) | none. Per Windows user and terminal profile, not per POS user |
| Staleness | `SavedAtUtc` is written but never read | `SavedAtUtc` and `TableCode` are written but never read |

### 6.2 Coverage
| Requirement | Status |
|---|---|
| Independent drafts per customer group at the same table | **Wrong**: one slot per table (DRF-001) |
| Per table | Implemented |
| Per joined group | Partial: on the primary table's slot only |
| Multiple takeaway / multiple delivery | **Wrong**: one shared slot each, -1 and -2 (DRF-001) |
| Per active-order append | Partial: shares the table slot and overwrites the new-order draft (DRF-002) |
| Per authenticated staff | Missing (DRF-004) |
| Distinguish local unsent / server-held / submitted / pending-uncertain | Partial: `PendingKey` exists but the UI says "Unsent items from earlier were restored" for both (DRF-006) |
| Survive navigation, restart, network loss | Implemented (storage is persistent; atomic temp+move on desktop, `LocalDraftStore.cs:101-103`) |
| Not visible after logout or user switch | Missing (DRF-004) |
| A stale draft does not reach a new occupant | Missing (DRF-005) |
| Android can edit or send a server-held draft | Missing (ORD-003) |

### 6.3 Issues

#### DRF-001 — One draft slot per table, one for all takeaway, one for all delivery — **P1** (wrong-customer risk)
- **Evidence:** `DraftStore.cs:67,75,94-97`; `OrderBuilderPage.razor:412,487-493`; `LocalDraftStore.cs:117`;
  `OrderBuilderViewModel.cs:1011-1013`.
- **Reproduction:** Android table T5, Bill A, chairs 1-2. The waiter starts the order (Idli×4) without sending. A second
  group takes chairs 3-4 (Bill B) and the waiter opens "New order". Bill A's lines are restored into Bill B's builder,
  with only the banner "Unsent items from earlier were restored", and they are sent for Bill B. Takeaway works the same
  way: customer 2's builder opens customer 1's cart.
- **Root cause:** the key has no order, group, channel instance or user dimension.
- **Proposed fix:** a composite key `DraftScope(int UserId, string Channel, int? TableId, string? BillLetter,
  string? ChairSet, int? OrderId, Guid LocalId)` serialized as
  `"hotelpos.draft.u{UserId}.{Channel}.{TableId|0}.{BillLetter|-}.{OrderId|new}.{LocalId}"`. The desktop file name is the
  same string. Takeaway and delivery get a fresh `LocalId` for each "New takeaway". Add a draft picker that lists all
  drafts the user owns. Keep reading legacy `hotelpos.draft.{n}` keys once, then migrate them into the new key with
  `UserId` = current user.
- **Verification:** `tests/HotelPOS.Client.Tests/DraftAndDeviceTests.cs`,
  `TwoBillLettersOnOneTable_KeepIndependentDrafts` and `TwoTakeaways_KeepIndependentDrafts`. Desktop
  `tests/HotelPOS.Desktop.Tests/Orders/OrderBuilderTests.cs`, same scenarios.

#### DRF-002 — Opening a different builder on the same slot destroys an uncertain send's draft and its `PendingKey` → duplicate order — **P0**
- **Evidence:** desktop `OrderBuilderViewModel.cs:1012-1013` (mismatch, so not restored), then `:1068` →
  `SaveLocalDraft` → `:1103-1106` deletes the slot when the new cart is empty and has no key. Android: the first
  `Change` → `PersistAsync` overwrites the slot (`OrderBuilderPage.razor:726-734`).
- **Reproduction:** desktop takeaway order sent and the server timed out, so the draft is kept with PendingKey K1
  (`:927-929`). The cashier opens "Add items" on another takeaway order. Slot -1 is deleted on open. The waiter re-enters
  the first customer's items and sends with a new key K2. If K1 had committed, there are now 2 takeaway orders, 2 KOTs
  and stock deducted twice. Takeaway has no table guard to refuse the second create.
- **Root cause:** a shared slot plus "empty cart deletes the slot".
- **Proposed fix:** DRF-001 keying. In addition, never delete or overwrite a slot whose `PendingKey != null` unless the
  same scope confirms it. `ILocalDraftStore.Save` and `DraftStore.SaveAsync` refuse when the existing record has a
  different scope and a `PendingKey`. Show "1 order awaiting confirmation" on the floor and orders pages.
- **Verification:** `OrderBuilderTests.UncertainTakeaway_IsNotErasedByOpeningAnotherTakeawayAppend`. Client test of the
  same name.

#### DRF-003 — Android cannot resume, edit or send a server-held draft — **P1**
Same root cause as ORD-003. Evidence: `MyOrdersPage.razor:275-287`; `TableDetailsPage.razor:590`; `WaiterApi.cs:115-116`
has no caller. Fix and test: see ORD-003.

#### DRF-004 — Drafts are not scoped to the signed-in user and survive sign-out — **P2**
- **Evidence:** `WebAuthState.cs:130-138` (no draft cleanup); the key has no user (`DraftStore.cs:67`). Desktop path
  `AppPaths.cs:31` (Windows profile).
- **Reproduction:** waiter A leaves an unsent cart on T5 and signs out. Waiter B signs in on the same phone, opens T5,
  sees A's items and can send them under B's name.
- **Proposed fix:** put `UserId` in the key (DRF-001). `TablesWithDraftsAsync(userId)` filters by it. Do not delete
  another user's drafts on sign-out (they may hold a PendingKey); hide them instead.
- **Verification:** `DraftAndDeviceTests.DraftOfAnotherUser_IsNotRestored`.

#### DRF-005 — A stale draft is restored for the next party at the same table — **P2**
- **Evidence:** `SavedAtUtc` is never compared (`DraftStore.cs:62`; `LocalDraftStore.cs:53`). The restore checks only
  `OrderId == null` (`OrderBuilderPage.razor:488`).
- **Reproduction:** an unsent T5 draft from lunch. The party leaves and the table is reset. At dinner a new party sits
  at T5 and the lunch lines are restored.
- **Proposed fix:** store `TableSessionStartedAtUtc` (from `Table.OccupiedAt`, `Domain/Floor/Table.cs:31`, exposed on `TableDto` if it is not there already; or a new `Table.SessionId Guid`
  regenerated on `AttachOrder`/`Free`). Restore only if it matches. Otherwise show "Old draft from 12:40 — discard / keep".
- **Verification:** `DraftAndDeviceTests.DraftFromAPreviousOccupancy_IsOfferedNotAutoRestored`.

#### DRF-006 — Pending-uncertain sends are shown as "unsent" — **P2**
- **Evidence:** `OrderBuilderPage.razor:48-51` (same banner whether `PendingKey` is set or not). The desktop shows the
  banner only during the current session (`OrderBuilderViewModel.cs:929`).
- **Impact:** the waiter edits the cart, the next send gets `IDEMPOTENCY_KEY_REUSED`, and only then is the key dropped.
  Combined with DRF-002, that leads to a duplicate.
- **Proposed fix:** `DraftState { LocalUnsent, PendingConfirmation, ServerHeld }`. When the state is
  `PendingConfirmation`, lock the cart and offer "Check status": `GET api/orders?idempotencyKey=` (new query on
  `Orders.IdempotencyKey`/`OrderBatchKeys`).
- **Verification:** `WaiterScreensTests.PendingDraft_IsReadOnly_UntilConfirmed`.

#### DRF-007 — The table route with a resolved current order saves the draft under one id and looks for it under another — **P3**
- **Evidence:** saved with `EffectiveOrderId = _resolvedOrderId` (`OrderBuilderPage.razor:373,734`), compared with the
  route `OrderId` (null) (`:488`). `_resolvedOrderId` is set after the load (`:500-502, 590-597`).
- **Impact:** after an app restart the append draft and its key are not restored. A retry with a new key can duplicate
  the batch (ORD-001 path).
- **Proposed fix:** compare against `EffectiveOrderId` after `RefreshTableContextAsync`, or always navigate to the
  `/order/{id}/add` route.
- **Verification:** `WaiterScreensTests.ResolvedAppendDraft_IsRestoredAfterReload`.

### 6.4 Draft tests that exist
- `tests/HotelPOS.Client.Tests/DraftAndDeviceTests.cs:12` `Draft_RoundTrips_PerTable_AndKeepsThePendingKey` and `:43`
  `CorruptDraft_IsDropped_NotThrown`.
- `tests/HotelPOS.Desktop.Tests/Orders/OrderBuilderTests.cs:182`
  `AnUnconfirmedSend_KeepsTheDraftAndItsKey_SoTheRetryCannotDuplicateTheOrder`.
- Gaps: multiple groups at one table, multiple takeaways, user switch, stale occupancy, cross-mode overwrite, Android held
  resume.
