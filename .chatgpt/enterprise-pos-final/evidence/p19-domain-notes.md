# Phase 19 test wave A: HotelPOS.Domain.Tests (branch feature/t-domain, from 39733af)

## Counts
| | Passed | Failed | Skipped | Total | Log |
|---|---|---|---|---|---|
| Before (existing tests on the Phase 1-18 + wave production code) | 693 | 0 | 0 | 693 | p19-domain-run1.log |
| Middle (new tests, first full run) | 809 | 1 | 0 | 810 | p19-domain-run2.log is the green re-run after the fixes (810/810) |
| After | 812 | 0 | 0 | 812 | p19-domain-final.log |

3 full runs (limit 4). Build: 0 errors, 0 warnings.

## Failures of the existing tests
None. All 693 existing Domain tests passed unchanged on the merged head: Phases 7-18 and the wave changed no Domain behaviour that an
existing Domain test pinned (the expected-break lists in 33 for Domain were empty or concerned Application/Api/Client/Desktop).
No test was edited, weakened, skipped or deleted.

## Failures of NEW tests = real bugs in new production code (case b), fixed minimally
1. `Restaurant_Pos/src/HotelPOS.Domain/Billing/Bill.cs` `SetItemDiscount` (Phase 10, BD-13).
   The comment, the API validator (`Value >= 0`) and the handler (`request.Value == 0` skips the approval) all say "value 0 removes the line
   discount", but the domain called `Discount.CheckValue`, which rejects 0 ("must be more than zero"). Removing a line discount through
   `POST bills/{id}/items/discount` with Value 0 would have thrown a DomainException (400/422) instead of clearing it. Fix: `CheckValue` is
   skipped when `value == 0`; every other value (negative, > 100 %, > 2 decimals) is still refused. Test:
   `BillPhase10Tests.ItemDiscount_FixedAmount_ZeroRemoves_AndMoreThanTheLineIsRefused`. The Application agent should add/expect a
   handler test for "remove line discount".
2. `Restaurant_Pos/src/HotelPOS.Contracts/Presentation/StatusPresentation.cs` `For(ReservationStatus)` (Phase 4 added
   `ReservationStatus.AutoReleased`, Phase 13 never mapped it).
   `StatusPresentation.For(AutoReleased)` threw `ArgumentOutOfRangeException`, and so did the lazy reverse map
   `StatusStates.Of(StatusDisplay)` (`BuildReverseMap` enumerates every enum value). Every desktop/Android chip that resolves a state from a
   display would have thrown. Fix: `AutoReleased => new("Released", StatusTone.Neutral, "clock")` (wording is my choice; owner may
   rename; Client/Desktop tests that pin the label list of reservation statuses, if any, need the new row). Test:
   `StatusStatesTests.EveryTableOrderTicketChairPaymentBillAndReservationStatus_HasADisplay...` and the Unknown-type test.

PRODUCTION FILES CHANGED: those two only (2 lines in StatusPresentation.cs, 6 in Bill.cs).

## Tests added (119 new, all in Restaurant_Pos/tests/HotelPOS.Domain.Tests)
- `Kitchen/KitchenPhase8Tests.cs` (10): recall reason/count/timestamps/uncollected-reminder reset, blank reason, recall only from Ready,
  HandOver `CollectedBy` (trim, blank, needs Ready), waiter pickup has no collector, header snapshot (KIT-010), `ReduceItemQuantity`
  (ORD-007) incl. refusals, `KitchenVoidTicket` amendments (slip, reason, waste, approval).
- `Orders/OrderItemAmendTests.cs` (11): `ReduceQuantity` / `ChangeNotes` / `RemoveModifiers` on a Sent line, refusals on a Draft or Cancelled
  line, batch numbers after `AppendBatch`; `OrderIdempotencyKeyTests` (append key, creation key).
- `Billing/BillPhase10Tests.cs` (33 cases): line discount first then bill discount (worked numbers 577.50 / 519.75), fixed/zero/over-the-line,
  unknown line, after finalize; fixed bill discount cap after line discounts; split by quantity (discount follows the units, totals add up,
  `SplitOriginalGrandTotal`, bad quantities, one line must stay); `ReversePayment` (pay again, partial, reason, not-settled, unknown payment);
  gateway verification (pending does not count, verify, reject, settle by other money fails pending ones, verify that no longer fits,
  cash/manual never pending, void fails pending); receipt print status; `FinalizeWithoutNumber` + `AssignInvoiceNumber` (once only, free bill
  settles at once); `InvoiceNumberFormatter.PeriodKey` financial-year cases (8) and `Format` limits; seller snapshot kept and inherited by a split.
- `Cash/CashShiftPhase10Tests.cs` (9): `ReopenCount`, snapshot cleared, revision row, force-closed reopen, variance needs reason,
  `CashAdjustment` reversal sum (BD-25), `CashShiftMethodCount.Variance`, non-cash reconciliation variance.
- `Menu/MenuPhase11Tests.cs` (22): manual sold-out switch vs stock (STK-004, DEC-2), `RestoreStockState`, `RequiresPreparation`,
  `StockUnitsPerPortion` (default 1, stored, null keeps, limits 0 / 1000 / 3 decimals), station pickup reminder semantics, category parent.
- `Common/PhaseAdditionsTests.cs` (34): `BusinessTimeZone` (IANA and Windows ids, fallback), `Device` secret enrol/reset (SEC-001),
  `PrintLogEntry` original flag / auto-print / reprint reason / kitchen labels, `StatusStates` for all 12 states (label, icon, unique slug,
  round trip) and every table/chair/order/ticket/payment/bill/reservation status.
Already covered by Phase 4-6 tests, so not duplicated: TableGroup, chairs lifecycle, supplemental orders, table occupancy, state-machine matrix.

## Still failing
None.

## Suspicious / worth a look in the new code (not changed)
- `StatusPresentation` is claimed "exhaustive with tests that catch a new member", but those tests live in Client.Tests; nothing in Domain/Contracts
  caught `AutoReleased` for three phases. The new Domain test now does.
- `KitchenOrder.ReduceItemQuantity` does not check the ticket status (a Completed/Cancelled ticket can still be reduced); the order line check
  (`Status == Sent`) is the only guard. Probably fine because the handler loads open tickets only.
- `KitchenOrder.Recall` accepts a null/blank reason (no domain rule); a "reason required" rule, if wanted by 07/38, lives only in the handler (not checked here).
- `Payment.MarkPending` stores a pending gateway payment with `Status = Voided`; any report that filters `Status == Completed` ignores it (intended),
  but any query that treats `Voided` as "payment cancelled" (UI lists, day-end exceptions) will show it as cancelled until verified.
- `Bill.SplitOff` by quantity: partial lines are split with `Money(discount * q / Quantity)` and the remainder stays, so line discounts
  never gain or lose a paisa (verified for 40 over 4 units); tax rounding per part was not examined beyond the sum of grand totals in the
  no-round-off case.
- `MenuItem.RestoreStockState(.., manuallyUnavailable: null)` derives the switch with an operator-precedence expression
  (`!isAvailable && !(...)`), correct as tested but easy to misread; the explicit parameter is the safe path.
- `Category.SetParent` only refuses self-parenting; cycles and depth > 1 rely on the handlers (comment says so).
