# Final gap closure - BILLING agent notes

Branch `fpg/billing` (worktree `HotelPOS-fpg-billing`, from 751edf8). Logs next to this file: `fpg-billing-*.log`.
Scope: prove the cashier and money flows with tests, fix real defects test-first. No redesign. No shared doc (03, 07, 28, 31, 32, 33, 38, 39) edited.

## Commits
1. `d3be1d3` fix(billing): cash above the balance needs the tendered figure; receipt printer failure cannot break a settled payment (production fix + 12 tests)
2. `fa4a535` test(billing): historical invoice reprint stays as issued; payment retry and receipt-print failure never charge twice (API)
3. notes and final logs (last commit on the branch, see `git log`)

## Defects found and fixed (all RED first, see `fpg-billing-app-run1.log`, `fpg-billing-desktop-run1.log`)
| # | Defect | Fix | Test (was RED) |
|---|---|---|---|
| D1 | Cash `Amount` above the balance with no `Tendered` was accepted and treated as "tendered = amount", so a mistyped 99999 on a 525 bill gave change 99474 and the receipt said so (p19-app suspicious item 4). Reachable on Desktop (the Amount box is editable for cash; blank "received" fell back to Amount) and over the API. | `Bill.AddPayment` throws `VALIDATION_ERROR` when cash Amount > balance and Tendered is null (one rule, all clients). Desktop `PaymentViewModel` shows "Enter the cash received to give change..." and keeps CONFIRM disabled. | `CashierMoneyFlowTests.CashAboveTheBalance_NeedsTheTenderedCash...`, `BillingViewModelTests.Cash_AboveTheBalance_NeedsTheCashReceived...`, domain `BillTests` (2), API test (400) |
| D2 | Desktop: a receipt printer that THROWS after a successful payment (not a queued print that fails) escaped `ConfirmPaymentAsync`: the PAID panel never showed, change was not displayed, and in a split payment the remaining lines were never sent. (PAY-004 handled only the queued "Failed" outcome.) | `AutoPrintReceiptAsync` catches the exception, warns, reports the receipt as Failed to the server (banner + Reprint), and the flow continues. | `BillingViewModelTests.APrinterThatFailsAfterPayment_StillShowsPaid_TakesTheMoneyOnce_AndTheReprintOnlyPrints` |

Everything else proved correct with no production change (see "Tests added").

## Tests added
Application (real PostgreSQL), `Billing/CashierMoneyFlowTests` (8):
- direct cashier takeaway, part cash with change then UPI: every payment names the cashier's shift, drawer = float + applied cash only, UPI excluded;
- held (draft) order cannot be billed until sent, then card payment, card never in the drawer;
- dine-in: bill requested, append refused (WITHDRAW_BILL_FIRST), withdraw + append + re-request = one bill for both, paid; supplemental order after payment = its own bill, paid by UPI; totals and drawer exact;
- mixed bill paid in parts at two counters: BILL_CLAIMED until released, each part in the shift of the cashier who took it, card part not in B's drawer;
- cash above balance needs Tendered (D1); cash equal/below balance needs none;
- card refund after the original shift closed (next business day): refund row in the current shift, no change to expected cash, shift report card refund, payments report of the refund day shows the refund (BD-08);
- receipt print failure changes no money; replay with the same key is one payment; a fresh key on a settled bill is `INVALID_STATE_TRANSITION`; `Printed` is never downgraded by a late `Failed`.

`Billing/HistoricalDocumentTests` (1): after restaurant name/address/phone/GSTIN, dish name, price, HSN and tax rate all change, GetInvoiceDocument, GetReceiptDocument and GetBill still show the issued values (BIL-007 / RPT-006 hold; no defect).

API: `PaymentRetryAndReceiptApiTests` (1, one HTTP scenario): cash over balance without Tendered = 400; payment with change; receipt-print Failed/Printed/late Failed; replay with same key = stored answer (`Idempotent-Replayed`); stored answer deleted = payment row still stops a second charge; same key different amount = 409; fresh key on settled bill refused; one payment row; X-report expected cash = float + sale once.

Desktop: 2 in `BillingViewModelTests` (D1 rule, D2 printer failure).
Domain: 2 in `BillTests` (D1).

Already covered before this wave (not duplicated): refund in a later shift, refund after day-end (daily sales), payment in flight vs shift close, shortage adjustment, refund retry key (MoneyScenarioTests); expected cash with refunds and movements (ShiftTests); mixed cash/UPI/card + UPI refund over HTTP (ShiftReconciliationApiTests); desktop retry keeps its key (BillingViewModelTests); closed GST period + refund (PeriodCloseTests).

## Existing tests changed
- `HotelPOS.Domain.Tests/Billing/BillTests.CashAboveTheBalance_SettlesAndHandsBackChange`: now passes `tendered: 700m`. It asserted the old accept-silently policy (D1); the assertions on amount, tendered, change and status are unchanged. This is the only existing test touched.
- `BillingViewModelTests.DetailViewModel` helper: optional `printer` parameter (test plumbing).

## Final runs
Logs: `fpg-billing-app-final.log`, `fpg-billing-api-final.log`, `fpg-billing-api-rerun.log`, `fpg-billing-desktop-final.log` (Domain: `fpg-billing-domain-run1.log`).
- Domain 814 passed (run before the later test-only commits; no domain change since).
- Application 571/571 passed (20 min).
- Api 329 tests: first full run 316 passed, 13 failed in CapabilitiesApiTests, SeatGroupApiTests, FloorOverviewApiTests, OrdersApiTests. Cause: `Npgsql ... Timeout during reading attempt` in class cleanup (machine busy with the other four parallel agents) plus one event-order timing assert; none touch billing code. Re-running those four classes alone: 22/22 passed. So all 329 pass, but not in one single run.
- Desktop 715: 713 passed, 2 skipped (live-API screenshot flow and server-outage test, skipped by design before this work), 0 failed.

## Rulings
- Ruling: cash above the balance requires an explicit Tendered (reject otherwise) - safest for a till: the change figure is a statement by the cashier, not a default; a typo can no longer invent a huge change - cost if wrong: an older client that sends Amount > balance for cash without Tendered gets a 400 and must send Tendered (Desktop always did; Android has no payments per BD-17). **OWNER DECISION to confirm** (behaviour change, not only a test).
- Ruling: a throwing receipt printer must never undo or hide a taken payment; report the receipt Failed and offer Reprint - money is already committed, the printer is a convenience - cost if wrong: none for money; a warning toast the cashier may find noisy.
- Ruling: closed GST period no longer refuses refunds - report only, NOT changed (p19-app item 5; `PeriodCloseTests` already pins it): refund is a movement of the refund day, a credit note belongs to the period it is issued in - cost if wrong: the lock protects the return but not the money; CA must confirm.
- Ruling: a cash refund that exceeds the open shift's drawer is not blocked (expected cash may go negative, e.g. refund on a fresh shift with float 0) - refusing would strand a guest at the counter; the Z report shows the shortfall - cost if wrong: cash paid out of a drawer that "had none" is only visible at close. Owner to confirm (recommended: warn, do not block).
- Ruling: receipt `Method` label and `CurrencySymbol`/footer are read live on reprint (a renamed payment method relabels an old receipt); the seller block, item names, prices, HSN, tax rates and totals are frozen - methods and footer are not statutory content - cost if wrong: an old receipt shows the new method name.

## Owner / accountant decisions still open (recommended default in brackets)
1. D1 over-tender rule above (reject without Tendered). Confirm.
2. BD-08 refund dating and BD-09 recognition dates: refund posted on the refund day to the current shift. [keep]
3. Refund when the closed GST period contains the sale (CA): [keep allow; credit note in the refund month; add a visible "prior-period credit note" tag in GST reports if the CA wants it].
4. BD-10 invoice number at Finalize / void keeps the number as cancelled. [keep; CA]
5. BD-11 invoice series reset: calendar year vs financial year (1 April). [Indian practice is financial year: ask CA; setting `Billing.InvoiceResetPeriod` exists]
6. BD-12 split rounding, each split part its own invoice and round-off. [keep]
7. BD-14 inter-state/IGST: no place-of-supply UI. [keep]
8. BD-15 packaging charge taxed at item rate (composite supply). [keep; CA]
9. Pending gateway payment on a bill that is then settled by another method is marked Failed automatically (`Bill.Settle`): if the guest really paid on the gateway, that money is not on the bill. [keep; add a manager alert / reconcile list before enabling a real gateway]
10. Cash refund bigger than the drawer: warn or block? [warn only]
11. Approval failure counter and approval tokens are in-memory (lost on restart, not shared by two API instances) - fine for one PC; revisit before a second API instance.
12. Tendered/change on a split payment line: split lines never carry Tendered, so change is only possible on a single cash payment. [keep; document in the cashier guide]
13. Retried payment keeps the first attempt's request: if the cashier edits the received cash between a lost answer and the retry, the first Tendered is what the server takes. [keep; the screen shows "will not be taken twice"]

## Not done
- Android cashier surfaces (BD-17, none by decision).
- No real printer, cash drawer, gateway, phone or clean-VM run; Desktop checks are view-model level.
- No change to the settle-to-kitchen closure (kitchen agent's area); money assertions only.
- No new Desktop rendering/screenshots.
