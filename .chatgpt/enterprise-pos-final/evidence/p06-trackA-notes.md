# Phase 6 - Track A (server and contracts) notes

Branch `feature/p06-track-a` (worktree `HotelPOS-wt-A`), started at `62d8cc1` (end of Phase 5). Not pushed. Written for the merge step: the docs 03, 28, 31, 32, 33 and 39 were **not** edited on this branch; take the entries below from here. Track B (clients, drafts) is not in this branch.

## Commits
| Commit | Task | What |
|---|---|---|
| `4860b50` | Task 3 server part | idempotent submit, `AppendConflictDto`, one retry of a lost append race (ORD-009, ORD-010) |
| `038d6b4` | Task 4 | append rules by order state, withdraw bill request, supplemental orders, edit lock on every change (ORD-008, SEC-004, AO3); migration `Phase42_SupplementalOrders`; 07 updated |
| `80982f9` | Task 7 | concurrency and ownership matrix tests (AO4); no source change was needed |
| (last) | notes | this file and the p06a evidence logs |

## Issues
| Issue | Result | Note |
|---|---|---|
| ORD-008 | **Fixed** (server) | withdraw route + supplemental order + the three named refusals; no client UI yet |
| ORD-009 | **Fixed** (server) | `[Idempotent(KeyOptional = true)]` on submit, see Ruling 1; the clients still send no key on submit |
| ORD-010 | **Part-fixed** | server retries a keyed lost race once and describes the final 409 (`AppendConflictDto`); "Review & resend" UI is the later client step |
| SEC-004 | **Fixed** | the edit lock now holds for every change of an order (see Ruling 8) |
| AO3, AO4 | **Fixed** (server) | AO3 table in 07 is implemented; AO4 pinned by tests |
| RT-002, DRF-*, ORD-003, RT-010 | not in this track | Tasks 1, 2, 5, 6 belong to Track B / later |

## Rulings
Format: what - why - cost if wrong.
1. **Submit's idempotency key is optional.** `[Idempotent(KeyOptional = true)]` on `POST orders/{id}/submit`: a request with a key is replayed like any other, one without runs as before. - Both clients call submit without a key today, so a required key would turn every held-order send into a 400 until Track B sends keys. - A keyless retry still gets the old "already sent" 409; a later change to make the key required is one attribute flag.
2. **One server retry, keyed requests only.** A keyed append that lost a race (409 `CONCURRENCY_CONFLICT`) is run once more in a new transaction (`ConflictRetryBehavior`, outside `TransactionBehavior`); doc 11's proposal for ORD-010 said "only when the request has a key". After the second loss, or for an unkeyed append, the 409 carries `AppendConflictDto` (`Reason = "changed"`). - A loser used to need a hand resend (ORD-010). - Two terminals colliding twice in a row still get a 409 (client resends); extra work only under contention.
3. **`AppendConflictDto` replaces `OrderDetailDto` as the error data of an append 409** (locked, bill requested, invoice finalized, paid, closed, lost race). Searched Desktop and Android sources: nothing reads that data. - The plan asks for exactly this contract. - A client that read the old detail from an append 409 would get null.
4. **No new permission for "withdraw".** The plan's `bills.reopen` does not exist. Allowed: the order's owner (or any waiter when `AllowAnyWaiterToEditOrders` is on) or a user with `billing.operate`; blocked with 409 `BILL_CLAIMED` while another counter has claimed the bill; a manager (or admin) takes over a claimed bill and it is written to the audit row. The command carries `orders.create`. - Adding a permission needs seeding and a role screen change. - A restaurant that wants the withdraw limited further adds a permission later.
5. **Withdraw only while the bill is Open and unpaid.** A finalized invoice answers `INVOICE_FINALIZED` (manager reopens, existing approval flow); a payment on the bill answers `INVOICE_FINALIZED` too from withdraw, `ORDER_PAID` from append. Split bills: every part must be Open and unpaid. - AO3: a finalized invoice is never silently changed. - none.
6. **Withdraw reuses the existing realtime change types** (`BillUpdated` / `Reopened`, `OrderUpdated` / `BillReopened`); no new constants. - The cashier screens already drop a reopened bill. - A distinct "withdrawn" badge for the counter needs a new constant later.
7. **Supplemental order rules** (`POST orders/{id}/supplemental`, `CreateSupplementalOrderCommand`): the parent must be Paid or Completed, or Billed with a payment on its bill (part paid); anything else is `BUSINESS_RULE` ("add items to it"). `ParentOrderId` always points at the order that started the visit (never at another supplemental order). The new order is owned by the parent's waiter, copies guests and customer details, is billed on its own. Dine-in, fully paid: the party must still be sitting (its chairs are PaidSeated and linked); the chairs **move to the new order** (link reassigned, chairs back to Occupied) and it keeps the bill letter; shown as "Bill A+" in `SeatingLabel` of order detail and summary. A party that already left (chairs released at payment, `Floor.ReleaseChairsOn=Payment`, or departed) gets `BUSINESS_RULE` "start a new order". Dine-in, part paid: the new order shares the table, takes **no chairs and no bill letter**; the chairs stay with the first order until it is paid. A joined-tables party attaches the new order as the group's order only when the first order is fully paid. - The unique active-chair index forbids two orders on one chair, and a paid party that orders again is still one party; a part-paid first order still needs its balance. - If the owner prefers that a left party may also get a supplemental order, the chair step becomes optional; the part-paid chair split is the weakest point (a part-paid party that leaves leaves the second order seatless).
8. **Edit lock for every change, with a manager override.** `OrderSteps.LoadForChangeAsync` now refuses (409 `ORDER_LOCKED`, detail as data) when another user holds the lock (taken in the last 5 minutes, `OrderSteps.LockTtl`), for replace items, update, submit, transfer, assign/change chairs, mark departed, consolidate (and its preview), move, split, append; `CancelOrder` and `CancelOrderItem` check it as well. A user with `orders.edit.any` (manager, admin) is not blocked and the override is written as `Order.LockOverridden` (holder name and id). Lock times use `IClock` (an append used `DateTime.UtcNow`). - The plan's SEC-004 fix. - A lock left by a crashed client blocks other waiters for up to 5 minutes; managers override.
9. **A cashier cannot append to a waiter's order.** The AO4 row "cashier at counter" is answered by the existing ownership rule (`orders.edit.any` is a manager permission, `AllowAnyWaiterToEditOrders` is for waiters only); the counter's ways in are withdraw, reopen and supplemental. Pinned by `ACashierCannotAppendToAWaitersOrder_...`. - The 05 matrix did not give cashiers edit rights; no policy was invented. - If the owner wants cashiers to add items at the counter, that is a permission grant, not code.
10. **No backfill for `Phase42_SupplementalOrders`.** The column is nullable and no old order is a supplemental order. - Old data has no parent. - none.

## 28 changelog entries
### Phase 6 Track A - orders, additional ordering, supplemental orders
| Area | Entry |
|---|---|
| Migration `Phase42_SupplementalOrders` | `Orders.ParentOrderId integer NULL`, FK to `Orders` (Restrict), filtered index `IX_Orders_ParentOrderId` (`ParentOrderId IS NOT NULL`). No backfill. (The Phase41 names stay taken by Phase 5.) |
| `POST api/orders/{id}/submit` | `[Idempotent(KeyOptional = true)]`: with an `Idempotency-Key` the first answer is stored and replayed (`Idempotent-Replayed: true`); without one it behaves as before. `IdempotentAttribute.KeyOptional` is new. |
| `POST api/orders/{id}/withdraw-bill` | New. Body `WithdrawBillRequest { Reason, RowVersion }` (order row version). `orders.create` policy; handler rules in Ruling 4/5. 200 order detail (status back in the kitchen band, bill voided, chairs Occupied). Errors: 400 `VALIDATION_ERROR` (blank reason or version), 403, 404, 409 `INVALID_STATE_TRANSITION` (no bill request), 409 `INVOICE_FINALIZED`, 409 `BILL_CLAIMED`, 409 `CONCURRENCY_CONFLICT`. Optional key (replay). Audit `Order.BillWithdrawn`. |
| `POST api/orders/{id}/supplemental` | New, `[Idempotent]` (key required). Body `AppendOrderItemsRequest`. 201 order detail of the new order. Errors: 400 (no key / validation), 403, 404, 409 chair/stock/concurrency errors, 422 `BUSINESS_RULE` (order still open, or party left). Audit `Order.SupplementalCreated`. Authorization matrix +2 lines (`AMW-C`). |
| `POST api/orders/{id}/items` | Refusals by state: 409 `WITHDRAW_BILL_FIRST` (bill requested), `INVOICE_FINALIZED` (Billed, nothing paid), `ORDER_PAID` (Billed with a payment, Paid, Completed), `ORDER_LOCKED` (cancelled; or another user is editing). Error data is `AppendConflictDto`. These 409s are state dependent and are not stored for replay by the idempotency middleware (a retry with the same key succeeds once the state is fixed). A lost race is retried once on the server for keyed requests. |
| Contracts | New `AppendConflictDto { OrderRowVersion, Reason, CurrentItemsCount }`, `AppendConflictReasons` (`changed`, `locked`, `bill_requested`, `invoice_finalized`, `paid`, `closed`), `WithdrawBillRequest`; `OrderDetailDto.ParentOrderId` / `ParentOrderNumber`, `OrderSummaryDto.ParentOrderId`; error codes `WITHDRAW_BILL_FIRST`, `INVOICE_FINALIZED`, `ORDER_PAID` (all 409). `SeatingLabel` of a supplemental order reads "Bill A+". |
| Application | `WithdrawBillRequestCommand(OrderId, Reason, RowVersion)`, `CreateSupplementalOrderCommand(ParentOrderId, Input, IdempotencyKey)`, `ConflictRetryBehavior` + `IRetryOnConflict`, `OrderSteps.AppendConflict`, `OrderSteps.LockTtl`; audit actions `Order.BillWithdrawn`, `Order.SupplementalCreated`, `Order.LockOverridden`. |
| Domain | `Order.ParentOrderId` / `MarkSupplementalOf(parent)` (parent must be Billed, Paid or Completed, saved, not itself); `Chair.ResumeOrdering()` (PaidSeated or Occupied -> Occupied). No new enum value, no status change; 07 documents the withdraw trigger and the append-by-state table. |
| Behaviour | An edit lock held by another user now blocks every change of the order, not only an append; managers override and it is audited. |

## Existing tests changed
- `BillingTests.RequestBill_SnapshotsTheLines_LocksTheOrder_AndTellsTheCounter` and `OrderTests.Append_CreatesTheNextBatch_ButNotOnceABillWasRequested`: one assertion each, `ORDER_LOCKED` -> `WITHDRAW_BILL_FIRST` (behaviour changed on purpose, AO3).
- `tests/HotelPOS.Application.Tests/Support/TestDoubles.cs` (`TestCurrentUser`): a per-flow user (`UseUserInThisFlow`, like the existing per-flow device) so two users can act at the same moment; nothing changes for tests that do not use it.
- `tests/HotelPOS.Api.Tests/authorization-matrix.txt`: +2 intended lines.
No assertion was weakened or deleted.

## New tests
Domain `SupplementalOrderTests`, `ChairResumeTests` (+13); Application `AppendRulesTests` (14) and 9 new tests in `BillingTests`; Api `OrderAppendRulesApiTests` (4). Totals at the end of the branch: see the table below.

## Test counts (run one project at a time, `--no-build`, own test databases)
| Project | Passed | Failed | Skipped | Phase 5 gate | Delta |
|---|---|---|---|---|---|
| Domain | 693 | 0 | 0 | 680 | +13 |
| Application | 523 | 0 | 0 | 500 | +23 |
| Api | 279 | 0 | 0 | 275 | +4 |
| Client, Desktop | not run | | | 327, 570 (+2 skipped) | nothing in them was changed |

`dotnet build HotelPOS.sln`: 0 errors (11 warnings, the existing ones). Logs: `p06a-test-Domain.log`, `p06a-test-Application.log`, `p06a-test-Api.log`.


## What was seen red, and what was not
- Task 3: all new Application tests and `Submit_RetriedWithSameKey_ReplaysSuccess` were run red before the code (the retry-race test failed for real, with a lost race). `Submit_WithoutAKey_StillWorks` and `ConflictRetry_DoesNotRunAnUnkeyedCommandAgain...` pass before and after on purpose (they guard compatibility).
- Task 4: 11 Application tests red before the handlers (compile-red for the Domain tests, which were then written to pass). The Api test `AppendWhileBillRequested_Is409WithdrawBillFirst_AndAfterTheWithdrawTheSameKeyAppends` was written after the routes existed; it was shown red by taking the three new codes out of the middleware's state-dependent list for one run. `Supplemental_NeedsAKey_...` was not seen red.
- Task 7: every test passed on the first run (the behaviour came from Tasks 3 and 4). The two concurrency tests were shown red by switching the retry off for one run; `AppendAndCancelAtOnce...` and `AppendAndRequestBillAtOnce...` were never seen red and, being timing-based, may not hit a collision on every run.

## Gaps and unverified
- Clients (Android, Desktop): no key on submit, no use of `AppendConflictDto`, the new error codes, `withdraw-bill` or `supplemental`; nothing in Client or Desktop was touched, so their test projects were not run. That is the merge step with Track B.
- Supplemental orders are tested for dine-in (fully paid and part paid) only; takeaway and delivery follow the same code (no chairs, parent's customer details) but have no test. A joined-tables party was not tested with a supplemental order.
- `Bill A+` is shown only in the order detail and summary labels; bills, KOTs and print documents still read "Bill A". Reports do not yet link a supplemental order to its parent.
- A part-paid parent keeps the chairs; if that party is marked departed first, the supplemental order has no chairs (see Ruling 7).
- No real-data check: the migration only adds a nullable column and ran on empty test databases.
