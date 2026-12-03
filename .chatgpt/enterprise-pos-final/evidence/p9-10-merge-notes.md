# Phase 9 + Phase 10 merge notes

Branch `feature/enterprise-restaurant-pos-final` (base d0c2d9c, Phases 1-8). Merged `feature/p9` (996c890, fast-forward) then `feature/p10` (d382f40, real merge). Code-only: no tests written or run, no EF migration created.

## Conflicts

Git reported only 3 textual conflicts (the 15 files the brief expected mostly auto-merged because the two phases touched different hunks). All resolved by keeping both sides:

| File | Resolution |
|---|---|
| `Contracts/Billing/BillingContracts.cs` (`PaymentDto`) | Kept P9 `ReceiptPrintStatus` and P10 `IsReversal`, `CanReverse`. |
| `Application/Features/Billing/BillSteps.cs` (payment projection) | Kept P9 `ReceiptPrintStatus = p.ReceiptPrintStatus` plus P10 `IsReversal`, `CanReverse = bill.CanReverse(p)`. |
| `Api/Controllers/BillingControllers.cs` | Kept P9 `payments/{id}/receipt-print`, `combine` and P10 `{id}/payments/reverse`, `{id}/items/discount` (all four routes exist). |

Auto-merged without conflict (checked that no markers remain): `authorization-matrix.txt` (both route sets present, no duplicate lines; P10 added `items/discount` and `payments/reverse`, P9 added `combine`, `receipt-print`, `cashier/workspace`), `CashContracts.cs`, `SplitBill.cs`, `ApplyBillDiscount.cs`, `ReopenBill.cs`, `PrintDocuments.cs`, `BillDetailViewModel.cs`, `Cashier.xaml`, `CashierWorkspaceViewModel.cs`, `AppHost.cs`, `DocumentPrinter.cs`, `Bill.cs`, `BillingConfigurations.cs`.

No rule or UI-layout conflict needed a ruling: Phase 10 did not touch Desktop, and Phase 9 did not touch money rules.

## Combined schema for the later migration (do NOT apply yet; no migration exists)

Suggested single migration `Phase4x_CashierWorkspace_GstPaymentShift`; the model snapshot is stale until it is added.

Existing tables, new columns:
- `MenuItems.RequiresPreparation` boolean NOT NULL DEFAULT true (P9)
- `Payments.ReceiptPrintStatus` int NOT NULL DEFAULT 0 (P9; 0 NotRequested, 1 Printed, 2 Failed)
- `Payments.IsReversal` bool NOT NULL DEFAULT false (P10)
- `Bills.SellerSnapshotJson` jsonb NULL; `Bills.SplitOriginalGrandTotal` numeric(18,2) NULL (P10)
- `BillItems.HsnSac` varchar(10) NULL; `BillItems.ItemDiscountAmount` numeric(18,2) NOT NULL DEFAULT 0; `BillItems.ItemDiscountReason` varchar(300) NULL (P10)
- `PaymentMethods.Verification` int NOT NULL DEFAULT 0 (P10)
- `CashShifts.ClosingSnapshotJson` jsonb NULL; `CashShifts.ReopenCount` int NOT NULL DEFAULT 0 (P10)

New tables (P10): `CashShiftRevisions` (unique `(ShiftId, Revision)`), `CashAdjustments` (indexes `(ShiftId)`, `(At)`), `CashShiftMethodCounts` (unique `(ShiftId, PaymentMethodId)`). Full column lists and backfill SQL are in `p10-notes.md` and `p9-notes.md`.

Seeded settings on first start (P10, `DbSeeder`): `Cash.SharedDrawer`, `Cash.RequireShiftForNonCash`, `Cash.AttributionCutoverUtc` (must equal deploy time, not an old dev DB value), `Billing.InvoiceResetPeriod`, `Business.TimeZoneId`.

## New API routes (both phases, for doc 28 later)
P9: `GET api/cashier/workspace`, `POST api/billing/combine`, `POST api/billing/payments/{paymentId}/receipt-print`. P10: `POST api/billing/{id}/payments/reverse`, `PUT api/billing/{id}/items/discount`.

## Dropped / ambiguous
- Nothing dropped.
- Ambiguous: P10 added `PaymentDto.IsReversal/CanReverse` and the cashier workspace (P9) does not yet render reversal rows or the Reverse action; the combined screens show a reversal row like any other payment row.
- A reversal payment row has `ReceiptPrintStatus` default 0 (NotRequested); P9's "receipt not printed" banner should not trigger for it. Not verified in the UI code (no test run).

## Gaps (still open after merge)
- P10 rules have no UI: payment reversal, line discount, no-shift override, per-method reconciliation, shift warnings, cash adjustments. P9 workspace is the place to bind them (planned later phase).
- All gaps listed in `p9-notes.md` and `p10-notes.md` remain (stacked layout below 1280 px, Android cashier queue BD-17, PAY-003 gateway verification, day-end/P&L not reading `CashAdjustments`, GSTR-1 seller GSTIN is live).
- No tests written or run on the merged result; whole-solution `dotnet build` of the merged tree: 0 errors, 12 warnings (Desktop obj/Debug cleared first).
- Tests that apply migrations and run the model through EF will fail until the migration is added.
