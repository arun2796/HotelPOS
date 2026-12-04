# Phase 10 notes - GST, payment, refund, cash shift (code-only, untested)

Branch `feature/p10` (worktree `HotelPOS-p10`), merged with `feature/enterprise-restaurant-pos-final` (Phases 7 and 8, head d0c2d9c) - merge had no conflicts.
Build only: no tests written or run, no EF migration created. Whole solution builds with 0 errors (see last section).

## Commits (oldest first)
- 147907c config: business time zone setting, invoice reset period, shared-drawer and shift-for-every-method settings (BD-06/07/11/24) - from the previous agent, kept
- 6ca0ed4 cash: payments and refunds belong to the signed-in cashier's shift, no-shift exception with manager approval, per-cashier pay-in/out, `[Idempotent(KeyOptional)]` on movements and collections - from the previous agent, kept (compiled clean, files not corrupted)
- c6994ce merge of `feature/enterprise-restaurant-pos-final` (Phases 7 and 8)
- dab5aa4 billing: payment reversal, split by quantity, line discounts, seller/HSN snapshot, IGST print, financial-year invoice period
- 186b622 cash: Z snapshot, revisions, shift adjustments, per-method reconciliation, close warnings, refunds counted on their own day
- (next commit) reopen reason, GST credit-note filter, receipt seller name, this note

## IDs now "Coded (untested)"
- PAY-001 / PAY-002 / SHF-002 / SHF-003 (BD-06, BD-07): `ShiftSteps.AttributeAsync` gives every payment, refund and reversal the shift id of the signed-in cashier's open shift on the terminal; other cashier's shift -> `SHIFT_BELONGS_TO_OTHER_CASHIER` unless `Cash.SharedDrawer` or a manager; no shift -> `SHIFT_REQUIRED`; `WithoutShift` + manager approval (`no-shift`) records an audited exception. Non-cash methods need a shift while `Cash.RequireShiftForNonCash` = true. Shift breakdown (expected cash) now counts only the CASH method of the shift's payments. Legacy device-and-time-window matching only for rows without a shift id and `PaidAt < Cash.AttributionCutoverUtc`.
- SHF-004: `CashShift.ClosingSnapshotJson` (the whole Z `ShiftReportDto`) written by close, hand-over and force-close; `ReportAsync` and `ToDtosAsync` return it for a closed shift (`FromSnapshot = true`), patched only with status, link to the next shift and row version. Later refunds of its payments no longer change a Z report.
- SHF-005 (BD-08): refund `BusinessDayScope.Today` (so a refund after day-end is allowed and posts to the refund's day and the current shift); DailySales / Hourly / Monthly sales and the dashboard take refunds from the refund payment rows by their own `PaidAt` (reversals excluded), not from `Bills.RefundedAmount` on the settlement day.
- SHF-006: `[Idempotent(KeyOptional = true)]` on `POST api/shifts/{id}/movements` and `POST api/day-end/{day}/collections` (previous agent). Key optional so old clients keep working.
- SHF-007 (BD-25): `CashAdjustment` row posted at close/hand-over/force-close when variance <> 0 (shortage negative); a reopen stores the closing snapshot as `CashShiftRevision` and posts the opposite amount, so a shift's adjustments always sum to its current variance. Exposed in `ShiftReportDto.Adjustments`.
- SHF-008: `ShiftReportDto.Warnings` - bills claimed by this terminal and part-paid invoices that took this shift's money (warning, never a block).
- PAY-005: `CashShiftMethodCount` per non-cash method; `MethodReconciliations` on close / hand-over / force-close requests; UPI and card fields still work and are written as rows of the same table; `ShiftPaymentRowDto.PaymentMethodId` added.
- PAY-003: `PaymentMethod.Verification` (Manual = 0, Gateway = 1) on create/update/DTO. Seed already marks UPI, Card and Wallet `RequiresReference`. No gateway exists, so nothing else changes.
- BIL-002 (BD-16): `Bill.ReversePayment` (Finalized only, full remaining amount, negative row with `IsReversal`, `PaidAmount` drops, invoice can be paid again, reopened or voided); `POST api/billing/{id}/payments/reverse`, manager approval action `payment-reverse` (billing.refund holders), cash goes back from the current shift. Refund of a Finalized (not settled) bill stays refused: reversal is the way (ruling below).
- BIL-003: reopening a Finalized bill requires a reason (`VALIDATION_ERROR` field `reason`).
- BIL-004 (BD-12): split by quantity - `SplitBillPart.Lines [{BillItemId, Quantity}]` next to the old `BillItemIds`; `BillItem.SplitQuantity` makes a sibling line with the same snapshot; the part keeps its own round-off; `SplitOriginalGrandTotal` stores the pre-split total on every part and the audit row.
- BIL-005 (BD-13): line discount (`BillItem.ItemDiscountAmount`, taken before the bill discount, included in `DiscountShare`, not in `DiscountAmount`); `PUT api/billing/{id}/items/discount`; above `MaxCashierDiscountPercent` a manager approves; predefined discounts now obey the same cap.
- BIL-006 (BD-14): invoice and bill detail print one IGST row per rate when place of supply differs from the seller state (`BillDetailDto.IsInterState`, rate table suppressed so renderers fall back to the tax rows).
- BIL-007 / RPT-006: `Bill.SellerSnapshotJson` (name, address, phone, GSTIN, state) stamped at Finalize; invoice, receipt name and bill detail read it, live values only when null (old bills). `BillItem.HsnSac` stamped at request-bill (menu HSN, else the default SAC); GST HSN summary uses `bi.HsnSac ?? mi.HsnSac`; print lines carry it.
- BIL-008 (BD-11, BD-24): invoice number month and period follow `Business.TimeZoneId`; `Billing.InvoiceResetPeriod` = Calendar (default) or FinancialYear (counter key `FY2026` for Apr 2026 - Mar 2027) under the Yearly policy; the number generator skips a number that already exists so a mid-year switch cannot collide.
- BD-24: `Business.TimeZoneId` (default Asia/Kolkata) drives the business-day window, `BusinessDays` calculator and the bill detail business day (previous agent + this phase).

## Schema changes NEEDING A MIGRATION (suggested name `Phase4x_GstPaymentShift`, integrator picks the number)
Existing tables, new columns:
- `Payments.IsReversal` bool NOT NULL DEFAULT false.
- `Bills.SellerSnapshotJson` jsonb NULL; `Bills.SplitOriginalGrandTotal` numeric(18,2) NULL.
- `BillItems.HsnSac` varchar(10) NULL; `BillItems.ItemDiscountAmount` numeric(18,2) NOT NULL DEFAULT 0; `BillItems.ItemDiscountReason` varchar(300) NULL.
- `PaymentMethods.Verification` int NOT NULL DEFAULT 0.
- `CashShifts.ClosingSnapshotJson` jsonb NULL; `CashShifts.ReopenCount` int NOT NULL DEFAULT 0.

New tables:
- `CashShiftRevisions` (no BaseEntity): `Id` int identity PK, `ShiftId` int NOT NULL FK -> `CashShifts` (Restrict), `Revision` int NOT NULL, `SnapshotJson` jsonb NOT NULL, `Reason` varchar(300) NOT NULL, `ApprovedBy` int NULL, `At` timestamptz NOT NULL. Unique index `(ShiftId, Revision)`.
- `CashAdjustments` (BaseEntity columns Id, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy): `ShiftId` int NOT NULL FK -> `CashShifts` (Restrict), `Amount` numeric(12,2) NOT NULL, `Reason` varchar(300) NOT NULL, `ApprovedBy` int NULL, `At` timestamptz NOT NULL. Indexes `(ShiftId)`, `(At)`.
- `CashShiftMethodCounts` (no BaseEntity): `Id` int identity PK, `ShiftId` int NOT NULL FK -> `CashShifts` (Cascade), `PaymentMethodId` int NOT NULL FK -> `PaymentMethods` (Restrict), `Expected` numeric(12,2) NOT NULL, `Counted` numeric(12,2) NOT NULL. Unique index `(ShiftId, PaymentMethodId)`.

New settings are seeded by `DbSeeder` on first start (no SQL needed): `Cash.SharedDrawer`, `Cash.RequireShiftForNonCash`, `Cash.AttributionCutoverUtc` (set to the first start of this version - the integrator must make sure that is the deploy time, not an old dev DB value), `Billing.InvoiceResetPeriod`, `Business.TimeZoneId`.

Backfill SQL (run in the migration after the columns exist; all optional and idempotent):
```sql
-- HSN of bill lines that are still on invoices (live menu value; only correct if HSN did not change since)
UPDATE "BillItems" bi SET "HsnSac" = mi."HsnSac"
FROM "OrderItems" oi JOIN "MenuItems" mi ON mi."Id" = oi."MenuItemId"
WHERE oi."Id" = bi."OrderItemId" AND bi."HsnSac" IS NULL AND mi."HsnSac" IS NOT NULL;

-- variance of already closed shifts becomes one adjustment row (status 2 HandedOver, 3 Closed, 4 ForceClosed)
INSERT INTO "CashAdjustments" ("ShiftId","Amount","Reason","ApprovedBy","At","CreatedAt")
SELECT s."Id", s."Variance", COALESCE(s."VarianceReason", s."ForcedReason", 'Variance at close (backfilled)'), s."VarianceApprovedBy", COALESCE(s."ClosedAt", now()), now()
FROM "CashShifts" s
WHERE s."Status" IN (2,3,4) AND s."Variance" IS NOT NULL AND s."Variance" <> 0
  AND NOT EXISTS (SELECT 1 FROM "CashAdjustments" a WHERE a."ShiftId" = s."Id");
```
No backfill for `SellerSnapshotJson` (the original seller values are unknown; copying today's settings would freeze today's values, which may differ - old bills keep reading live values) and none for `ClosingSnapshotJson` (old closed shifts keep the live recomputation). No backfill of `Payments.CashShiftId` for old non-cash payments: the cut-over time rule keeps the old device-and-time-window match for them.

## API / contract changes (for 28)
Additive only; old clients keep working (new request fields optional, new response fields have defaults).
- New: `POST api/billing/{id}/payments/reverse` (`ReversePaymentRequest {PaymentId, Reason, Approval?, WithoutShift, RowVersion}`, `Idempotency-Key` header required, roles A M C like refunds); `PUT api/billing/{id}/items/discount` (`SetItemDiscountRequest {BillItemId, Type, Value (0 removes), Reason?, Approval?, RowVersion}`).
- Changed behavior: `POST api/billing/{id}/payments` and `/refunds` now need an open shift of the signed-in cashier for every method (`SHIFT_REQUIRED` / new `SHIFT_BELONGS_TO_OTHER_CASHIER` 409); request fields `WithoutShift` (+ `NoShiftApproval` on payment) added. Refund day scope is Today. `POST .../reopen` on a Finalized bill rejects a blank reason. Predefined discounts above the cashier cap need approval. `POST .../split` accepts `Lines`.
- New request fields: `Close/HandOver/ForceCloseShiftRequest.MethodReconciliations`, `SavePaymentMethodRequest.Verification?`.
- New response fields: `PaymentDto.IsReversal/CanReverse`; `BillItemDto.HsnSac/ItemDiscountAmount/ItemDiscountReason`; `BillDetailDto.ItemDiscountAmount/IsInterState/SplitOriginalGrandTotal`; `PaymentMethodDto.Verification`; `ShiftPaymentRowDto.PaymentMethodId`; `ShiftReportDto.MethodReconciliations/Adjustments/Warnings/FromSnapshot`.
- New: error code `PAYMENT_NOT_REVERSIBLE` (409), `SHIFT_BELONGS_TO_OTHER_CASHIER` (409, previous agent); approval actions `no-shift`, `payment-reverse` (`ApprovalActions.All` extended); audit actions `Payment.Reversed`, `Bill.ItemDiscounted`; bill change type `PaymentReversed`.
- New settings: `Cash.SharedDrawer`, `Cash.RequireShiftForNonCash`, `Cash.AttributionCutoverUtc` (system, not public), `Billing.InvoiceResetPeriod`, `Business.TimeZoneId`.
- Report semantics: sales reports (daily/hourly/monthly, dashboard "today sales") subtract refunds on the refund's day. Table, waiter and revenue-per-chair reports stay bill-level net (refund follows its bill).
- `authorization-matrix.txt`: two lines added (reverse, items/discount).
- `IAppDbContext` gained `CashShiftRevisions`, `CashAdjustments`, `CashShiftMethodCounts`; `IShiftLocks.LockOpenShiftsOfDeviceAsync`.

## Rulings
- Ruling: refunding a Finalized bill is not allowed; a mistaken partial payment is undone with `ReversePayment` - why: `Refund` keeps `PaidAmount` and the sale next to its refund row (Phase 2B rule), which would leave the unsettled invoice with a wrong balance; reversal lowers `PaidAmount` and keeps both rows - cost if wrong: owner wants the credit-note style refund on unsettled invoices (small change in `Bill.Refund`).
- Ruling: a reversal reverses the whole remaining payment, not part of it - why: the case is a wrong method or amount, cashier takes it again correctly - cost: partial reversal needs an amount field.
- Ruling: reversal rows are never counted as refunds of a sale (excluded from sales refunds, GST credit notes, credit-note numbering) but are shown in the payments report as money returned - why: the sale did not happen yet - cost: payments report refund column mixes both; split later if the CA asks.
- Ruling: `payment-reverse` and `no-shift` approvals reuse existing permissions (`billing.refund`, `shift.manage`) instead of new `payments.reverse` / `payments.noshift` permission codes - why: adding permissions needs the role matrix migration and owner decision; docs 38 BD-07/BD-16 say "until the owner wants own permissions" - cost: a role cannot hold one without the other.
- Ruling: closing Z snapshot is the full `ShiftReportDto` JSON including Warnings and payment rows - why: simplest exact freeze - cost: a DTO field rename breaks deserialization of old snapshots (falls back to a live recount, never an error).
- Ruling: line discount is its own money column on `BillItem` and part of `DiscountShare`; `Bill.DiscountAmount` stays "bill-level only" - why: every tax, HSN and print reader already uses `LineSubtotal - DiscountShare`; invoices add both for the printed discount - cost: any new reader that computes taxable as `Subtotal - DiscountAmount` is wrong when a line discount exists (none found).
- Ruling: HSN snapshot = menu HSN else default SAC at request-bill time - why: freezes the value actually reported - cost: a later fix of a wrong SAC does not reach old bills (intended).
- Ruling: GSTR-1 / GSTR-3B keep the live seller GSTIN and state for the period, only HSN is read from the line snapshot - why: a return is filed per current registration and invoices of a period share one GSTIN - cost: if the GSTIN changed inside a filing period the return uses the new one.
- Ruling: BD-10 (invoice number at Finalize), BD-11 (calendar reset; FinancialYear is a setting), BD-15 (packaging taxed at the item rate), BD-12 (each split part has its own round-off), BD-14 (inter-state prints IGST) are implemented as the documented defaults in 38; nothing new was invented. They stay DEFAULTED and need the owner / CA to confirm.
- Ruling: switching `Billing.InvoiceResetPeriod` in the middle of a year restarts the counter under a new key; collisions are avoided by skipping used numbers, but the sequence will have a visible restart - why: cannot know the CA's intent - cost: a CA may require continuity; change the setting only at the start of a period.
- Ruling: timestamps in exports, PDFs and backup file names still use the server's local zone - why: out of this phase's scope (money rules) - cost: only labels, no figures.
- Ruling: UI is untouched (no Desktop/Android screens call reverse, line discount, `WithoutShift` or `MethodReconciliations`); the Phase 9 cashier workspace owns the screens - why: brief says keep UI minimal and avoid conflicts - cost: the rules are reachable by API only until Phase 9/19 binds them; payment screens will show SHIFT_REQUIRED for UPI/card without a shift.

## Proposed decision rows (for 38, not edited here)
- BD-29 proposal: `Cash.RequireShiftForNonCash` applies to refunds and reversals too (implemented so).
- BD-30 proposal: manager recording money without a shift (`no-shift`) must be audited with approver id (done) and shown in the day-end exceptions (not done).
- BD-31 proposal: reversal of a payment on an invoice older than today needs the day to be open (refund-style `Today` scope) - implemented as Today only.

## Existing tests expected to break (not touched)
- Any test that takes a UPI / card / wallet payment, or a refund, without opening a shift first now gets `SHIFT_REQUIRED` (Application `BillingTests`, `Cash/*`, `Gst/*`, `Reports/*` helpers; Api `PrePaymentBillingAndIdempotencyApiTests`, `ReconciliationApiTests`, `ShiftReconciliationApiTests`, `CashApiTests`). Cash tests where another cashier's shift is open on the same device now get `SHIFT_BELONGS_TO_OTHER_CASHIER`.
- `ReportTests.DailySales_SplitsBillsByBusinessDay_AndNetsRefunds` (refunds now on the refund day), `DayEndTests` that expect `DAY_CLOSED` for a refund after day-end.
- Tests that apply a predefined discount above the cashier cap without approval; tests for `ReopenBill` of a Finalized bill without a reason (`BillingTests` around line 339).
- `ShiftTests` that read a closed shift's figures after later refunds (now frozen), and that expect UPI/card reconciliation only through the two old fields (still work, extra rows appear).
- `BillTests` period key test still passes (new parameter optional). `PaymentMethodTests` / API tests that assert the exact `PaymentMethodDto` JSON gain `verification`.
- Any test double of `IAppDbContext` or `IShiftLocks` (none found in the repo).
- Model snapshot: `AppDbContext` has new entities and columns without a migration, so any test that applies migrations and then runs the model through EF will fail until the integrator adds the migration.

## Gaps
- Gate tests of the brief (6400 worked example, refund in a later shift, refund after day-end, payment during close) are not written: code-only mode.
- No UI for: payment reversal, line discount, no-shift override, per-method reconciliation, shift warnings, adjustments, IGST on the screen rate table, Z snapshot flag. Day-end and P&L do not yet read `CashAdjustments` (the data is there); day-end exceptions for no-shift payments not added.
- PAY-003 stops at the `Verification` flag: `Payment.VerificationStatus`, `ExternalTxnId` and "only verified counts toward PaidAmount" are not built (no gateway).
- BIL-004: "equal split" and "by amount" stay UI-side payment plans; no server API added.
- BIL-001 (settle closes open KOT) was done in Phase 8. RPT-002/003 (sales date = invoice day, GST date = finalize date) and RPT-007 (outstanding invoices) are other phases.
- Item discount has no approval trail column on the line (the audit row `Bill.ItemDiscounted` holds the approver).
- `Bill.SellerSnapshotJson` is not copied into the GSTR-1 JSON; the seller GSTIN there is live.
- Print: `BillDetailDto.IsInterState` is computed from `PlaceOfSupply` vs the seller state code only when the seller GSTIN is valid; with no GSTIN nothing is inter-state.

## Possible merge conflicts with Phase 9 (cashier workspace, `HotelPOS-p9`)
- `Contracts/Billing/BillingContracts.cs` (new fields on `PaymentDto`, `BillItemDto`, `BillDetailDto`, `PaymentMethodDto`, split request, new request records) and `Contracts/Cash/CashContracts.cs`: any Phase 9 additions in the same records will conflict textually (keep both sides).
- `Api/Controllers/BillingControllers.cs` (two endpoints added before the private `IdempotencyKey` property) and `tests/HotelPOS.Api.Tests/authorization-matrix.txt` (two lines, sorted next to `finalize` and `payments`).
- `Application/Features/Billing/BillSteps.cs` (`DetailAsync` mapping), `Commands/SplitBill.cs`, `Commands/ApplyBillDiscount.cs`, `Commands/ReopenBill.cs`, `Print/PrintDocuments.cs` if Phase 9 edits the invoice builder or the cashier queue queries.
- `Desktop` is not touched by this phase, so no Desktop conflicts expected; Phase 9 should bind `WithoutShift`, reverse, line discount and `MethodReconciliations` only after both merge.
- `Domain/Billing/Bill.cs`: `SplitOff` now has a second overload; Phase 9 code calling `SplitOff(ids, index, roundOff)` still compiles.

## Build
Whole-solution build result is recorded in the final report of the agent run (0 errors expected; WPF BG1002 glitch: delete `src/HotelPOS.Desktop/obj/Debug` and rebuild).
