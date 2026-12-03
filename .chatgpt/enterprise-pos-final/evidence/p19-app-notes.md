# Phase 19, Test Wave A: HotelPOS.Application.Tests (worktree HotelPOS-t-app, branch feature/t-app)

Base 39733af. Logs in this folder: `p19-app-run1.log` (first full run), `p19-app-run2-filtered.log` .. `p19-app-run6-filtered.log`
(filtered re-runs), `p19-app-run5-full.log` (second full run), `p19-app-final.log` (third and last full run).

## Counts
| | Total | Passed | Failed | Time |
|---|---|---|---|---|
| Before (run 1, untouched code at 39733af) | 526 | 453 | 73 | 15 m 52 s |
| After (final full run) | 562 | 562 | 0 | 13 m 04 s |

36 tests added (562 - 526). Full runs used: 3 (run 1, run 5, final). Nothing skipped, no assertion deleted, no test removed.

## Migrations
Phase43_Phases7to11, Phase47_PerfRealtimeReports, Phase48_DeviceSecrets and Phase49_CodeGaps **apply cleanly on an empty PostgreSQL database**
(`MigrateAsync` in the fixture; every test ran on that schema). New `MigrationBackfillTests` also prove: the four migrations are in
`__EFMigrationsHistory`, no pending migration, `Database.HasPendingModelChanges()` is false, 12 new columns exist, and the Phase 43
backfill SQL does what it says on real rows (shift variance becomes one `CashAdjustments` row and is idempotent; `ManuallyUnavailable`
set for a hand-switched-off dish and not for a sold-out counted one; `BillItems.HsnSac` and the ticket header snapshot filled from live data).
Phase 47/48/49 have no data SQL. NOT proven: the Phase 37-42 backfills on a copy of real data, `Down` migrations, btree_gist on an installer machine.

## Failures of run 1, grouped by root cause
(a) = the test encoded old behaviour a later phase changed on purpose; (b) = real bug; (c) = unclear.

| # | Root cause | Tests | Kind | Fix |
|---|---|---|---|---|
| 1 | Phase 10: every payment and refund (cash AND card/UPI, BD-29 `Cash.RequireShiftForNonCash` default true) needs the signed-in cashier's open shift on the terminal (`SHIFT_REQUIRED`) | 45 (Floor chair/group/occupancy, Gst report and period close, SettleKitchen, Consolidation, EqualShare, DayEnd, Shift) | (a) | helper, not the rule: `CashTestBase.OpensCounterShifts` (virtual, off for Shift/DayEnd tests that open shifts themselves, on for Floor/Gst/SettleKitchen/TableOccupancy/PaymentFlow); `AsCashierA/B` then open that cashier's shift; `AsManagerOnCounterA` for managers who pay or refund |
| 2 | Phase 10: `SHIFT_BELONGS_TO_OTHER_CASHIER` when two flows used one cashier on two terminals | `ShiftTests.TwoTerminalsPayingAtOnce` | (a) | each parallel flow signs in its own cashier (`UseUserInThisFlow`) |
| 3 | Phase 10: card without a shift is refused; payments of every method carry the shift id (3 rows, not 2) | `ShiftTests.CashWithoutAShift...` (renamed `..._AndSoIsCard_UnlessTheSettingIsOff`, now also proves the setting), `CashPaymentsRefundsAndMovements...` | (a) | |
| 4 | Phase 10 BD-08: a refund belongs to the refund day, so it is allowed after day-end and after a GST period close | `DayEndTests.RefundingABillOfAClosedDay...` (renamed), `PeriodCloseTests` x2 (`Close_Refuses...`, `Reopen_Needs...`) | (a) | now assert success, the refund row's date, closed day's daily sales untouched, October GSTR-1 without credit notes |
| 5 | Phase 10 BIL-007: HSN frozen at request-bill | `GstReportTests.TheHsnSummary...` | (a) | bill before the menu HSN change keeps 996331, bill after gets 210690 |
| 6 | Phase 10: reopen of a Finalized bill needs a reason (VALIDATION_ERROR before APPROVAL_REQUIRED); presets above the cashier cap need approval | `BillingTests.Reopen...`, `PredefinedDiscounts...` | (a) | added reason; preset 60 under the 10 % cap, plus a 100 preset that now needs approval |
| 7 | Phase 12 SEC-006: wrong approval passwords pause APPROVALS only (`ACCOUNT_LOCKED` on the approval, never the approver's login) | `AuthTests` x4, `BillingTests.Void_WithAWrongApproverPassword...` | (a) | assertions follow the ruling (and prove the login is untouched and the pause ends after 15 minutes). Two of the four only failed because the in-memory `ApprovalFailureCounter` singleton leaked a pause from an earlier test: the fixture now clears it between tests |
| 8 | Phase 12 SEC-003: realtime audiences are permissions, not role names | `PrintLogTests` x2, `DayEndReminderTests`, `BillingTests` x2 | (a) | assert `Audience.Permissions` |
| 9 | Phase 12: Admin permissions exclude the four kitchen floor permissions (`Permissions.NotForAdmin`) | `ValidatorTests.RolePermissionMap_GivesAdminEverything...` | (a) | compares with `All` minus `NotForAdmin` and pins that set |
| 10 | Phase 8: serve is owner-only; KOT copy label "REPRINT - NOT A NEW ORDER"; a failed first send keeps the original label (PRN-002); a fourth template type (`KotAmendment`) | `KitchenTests.Serve...`, `PrintLogTests` x4, `TemplateTests` x2 | (a) | KitchenTests also proves a second waiter gets FORBIDDEN; PrintLogTests also proves the next copy after the retry is the first DUPLICATE |
| 11 | Phase 11: new dishes need a tax or `Billing.DefaultTaxId`; re-import keeps live counts (STK-007); undo never rewrites the ledger (STK-005, dishes with ledger rows are deactivated, not deleted); a sold-out toggle also publishes `StockChanged` | `ImportTests` x3, `MenuTests.EveryMenuWrite...` | (a) | default tax set in the test; assertions follow the rulings |
| 12 | Phase 8 KIT-003: a manager picking up another waiter's order is `ManagerOverride`, and "picked by me" only lists `WaiterPickup` | `SettleKitchenTests.PickedHistoryForWaiter...` | (a) | the order's own waiter picks up and is granted `kitchen.view` for the query (see suspicious item 1) |
| 13 | Phase 18: two new Day-End workbook sheets | `DayEndTests.Run_TakesAVerifiedBackup...` | (a) | |
| 14 | Phase 16 PERF-005: the settings snapshot is per context; a setting changed by SQL inside the same scope is not seen | `DayEndReminderTests.TheTimeIsASetting...` | (a) | the reminder is built from a fresh scope, like the hosted service |
| 15 | Phase 11 STK-001/002 gap in AMEND (found by the new KitchenFlowTests, red first) | `KitchenFlowTests.AmendingFoodAlreadyBeingCooked...` | **(b)** | production fix below |

Test double change (infrastructure, not a weakening): `TestCurrentUser.HasPermission` no longer lets the Admin role bypass the permission list (Phase 12
removed that bypass in production). All 562 tests pass with the faithful double, which is also why the new handover test can prove Admin is refused.

## PRODUCTION code changed (the part to merge with care)
Only one fix, 2 files, commit 1a751d2:
- `Restaurant_Pos/src/HotelPOS.Application/Features/Orders/Commands/AmendOrderItem.cs` and `.../Orders/OrderStock.cs` (`WritePartOffAsync` gained an optional
  `StockMovementType wasteType = Waste`).
  Why: for a Cancel or QtyReduce of a line whose ticket is Preparing or Ready (started food), the amend marked `WasteRecorded = true` on the slip and kept the
  stock count down, but wrote NO stock movement. `CancelOrderItem` writes a release row plus a `PreparedCancelled` row for the same case, and the stock
  "Wasted" figures (`GetStockOverview`, `GetStockHistory`) sum those rows, so food cancelled through amend after the kitchen started was missing from them.
  The amend now calls `WritePartOffAsync` in every written-off case (`Waste` when the supervisor chose it, `PreparedCancelled` when the kitchen had started).
  Test first: `KitchenFlowTests.AmendingFoodAlreadyBeingCooked_NeedsAReasonAndAManager_AndIsWrittenOffEvenIfRestockWasAsked` failed (run 4) and passes (run 5).
  Behaviour for unstarted food and the default Restock path is unchanged; the count never changes in the written-off cases (as before).

## Tests added (36)
- `Cash/MoneyScenarioTests` (6): refund in a later shift (posts to the later shift, closed Z report stays as printed, FromSnapshot); refund after day-end (closed day's daily sales untouched, refund on the refund day); payment in flight while the shift closes (close waits, cash includes it, variance 0; a later payment is `SHIFT_REQUIRED`); shortage becomes an adjustment visible in the shift report and the Day End summary; reports of a seeded day equal raw `Payments`/`Bills` sums (payments report by method, daily sales, outstanding = invoiced minus paid); refund replay by idempotency key. The 6400 worked cash example already exists in `ShiftTests` (`ExpectedCash_AfterAFullCashRefund...`, green).
- `Billing/PaymentFlowTests` (7): line discount then bill discount worked GST example (1000, -100 line, -90 bill, taxable 810, tax 40.50, total 851 round-off 0.50); line discount over the cap needs a manager and keeps the approver; split by quantity (taxable and tax sums exact, totals within round-off, every part remembers the original total); payment reversal (money back, balance reopens, replay by key, invoice can be paid again, settled bill is `PAYMENT_NOT_REVERSIBLE`); gateway verification (Pending counts nowhere, verify with transaction id counts in its shift and settles, rejected never counts); gap-free invoice numbers with 6 good and 6 refused payments in parallel (exactly 1..6); a failed first payment does not use up a number. (The existing `Finalize_GivesGapFreeInvoiceNumbers_UnderParallelFinalisations` for 20 parallel finalizes was green in run 1.)
- `Kitchen/KitchenFlowTests` (4): counter handover (permission, Admin refused, dine-in refused, setting off, audit and collector); recall (waiter forbidden, reason required, approval when `Kitchen.RecallNeedsApproval`); amend Restock/Waste on unstarted food (count back / written off, ledger rows, slips); amend of started food (manager and reason needed, written off even when Restock is asked).
- `Cash/MigrationBackfillTests` (16): see Migrations.
- `Auth/ApprovalBindingTests` (3): token bound to requester and terminal and not spent by a wrong use; token for bill 12 not valid for bill 13 or for "any bill"; Admin without the `billing.void` permission row cannot approve.

Characterisation note: apart from the amend test, the new tests passed on first run because they pin behaviour that was already implemented; they were not seen red.
Existing and still green, so not duplicated: merged-table single bill (`JoinedTableSettlementTests`), supplemental order (`AppendRulesTests`), portions and stock rules (`PortionOrderTests`, `StockRulesTests`), payment idempotency (`BillingTests`), `IdempotencyStore`.

## Still failing
Nothing in this project. Not covered by any test (still open): a free bill (GrandTotal 0) and "finalize + settle in one command" (Phase 16 deferred number), cash-drawer pay-in/out in the day-end summary, no-shift exceptions in the day-end (`Exceptions`), payment plan (BIL-004 `PaymentPlan` query), GSTR-1 seller snapshot and `SELLER_GSTIN_CHANGED`, combine of split orders, stock overview with a switched-off dish, `StaffScope` per role, `TryEnrolAsync` race (needs a real relational provider; Api/Desktop side), hub secret.

## Suspicious things in the new code (not changed)
1. "Picked by me" is unreachable with the default roles: the query needs `kitchen.view`, which the Waiter role lacks, and `PickupPolicy.KindFor` records every pickup by a holder of `orders.edit.any` (the Manager) as `ManagerOverride` even on the manager's own order, while the filter lists only `WaiterPickup`. The test grants a waiter `kitchen.view` to exercise it. (c) needs an owner/design call.
2. Import undo of dishes it created that have ledger rows (stock opening rows): the dish is deactivated but keeps its stock count and no compensating row is written (the code comment says each count is taken back by a compensating row, which only happens for restored/updated dishes). The ledger is intact; the hidden dish just still shows a count.
3. `ApprovalFailureCounter` and `ApprovalTokens` are in-memory static/singleton state: lost on restart (documented) and NOT shared by two API instances; also leaks across tests unless cleared (fixture now does).
4. Cash payment above the balance without `Tendered` succeeds (treated as tendered, change given). Intended for cash, but a Cash `Amount` of 99999 is accepted silently; check the clients never show "Amount" for cash as the applied amount.
5. A closed GST period no longer refuses refunds of its invoices (BD-08 posts the refund to today). Consistent with GST credit-note dating, but the "period closed" lock now protects the return only, not the money; make sure the CA agrees before release.
6. The settings snapshot is per `DbContext` (PERF-005): any code that edits a setting through SQL or a second context and reads it again in the same scope sees the old value (only tests do this today).
7. Test-only: the `Admin` bypass in the double hid that Admin cannot hand over or recall (by design); worth a Desktop/Api test that the cashier-workspace buttons follow permissions, not the role name.

## Where the rest of the wave should look
Run order and timing: full run 13 to 16 minutes; the filtered reruns used here took 30 s to 7 min. Each run uses its own database (`TestPostgres.NewDatabase`), so parallel runs from other worktrees are safe.
