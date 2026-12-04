# 17 — Cash Shift, Exceptions & Report Reconciliation Audit

Read-only source audit, branch `feature/enterprise-restaurant-pos-final` @ 6e770eb, 2026-12-02. Paths relative to `Restaurant_Pos/src/` unless prefixed `tests/`. Billing/GST/payment-capture findings are in `16_BILLING_GST_PAYMENT_AUDIT.md` (BIL-/PAY- ids).

---

## (a) Current implementation

### a.1 Shift state machine (`HotelPOS.Domain/Cash/CashShift.cs`)
```
OpenShift ─► Open ──Close (count)──────► Closed ──┐
              │  ──HandOver (count)───► HandedOver (successor opens with counted cash as float; not reopenable)
              │  ──ForceClose (mgr)───► ForceClosed ─┤
              └─ AddMovement (PayIn/PayOut/TillVoucher)  ◄── Reopen (mgr, approval, reason; day not closed; no other open shift on device)
```
| Step | Code | Rules |
|---|---|---|
| Open | `OpenShift.cs:66-115` | one open shift per **device** and per **user** (`:117-128`, unique index); float = denomination count; business day = `IBusinessDayLock.TodayAsync` (cut-off 04:00, server `TimeZoneInfo.Local`, `BusinessDayCalculator.cs:49-54`, seed `DbSeeder.cs:56`) |
| Cash movement | `AddCashMovement.cs`, `CashShift.cs:70-76`, `CashMovement.cs:236-258` | reason required; out-movements > `CashPayOutApprovalLimit` (1000) need approval (`AddCashMovement.cs:84-87`); **no idempotency** |
| Count/close | `ShiftClosing.cs:22-72` (row lock `FOR UPDATE`, RowVersion, expected, variance reason, approval above `CashVarianceApprovalLimit` 100) → `CashShift.Close/HandOver/ForceClose` (`:78-110`) + `RecordNonCashReconciliation` (`:112-118`) |
| Reopen | `ReopenShift.cs:65-116`, `CashShift.cs:121-146` | clears expected/counted/variance and the close count; "before" values kept only in the audit row (`ReopenShift.cs:96, 111`) |
| Payment lock | `ShiftLocks.cs:25-31` `FOR SHARE` on the device's open shift inside the payment txn, so close waits for in-flight payments ✓ |

### a.2 Expected cash (`HotelPOS.Domain/Cash/ExpectedCash.cs`)
`Expected = Float + CashSales − CashRefunds + PayIns − PayOuts − TillVouchers` (`ExpectedCash.cs:13`), inputs from `ShiftSteps.BreakdownAsync` (`ShiftSteps.cs:91-98`): `Payments WHERE CashShiftId = shift AND Status == Completed`, positives = sales, negatives = refunds; cash payment `Amount` is the *applied* amount (change already returned, `Bill.cs:364-366`).

### a.3 Payment → shift attribution
| Method | Attribution | Code |
|---|---|---|
| Cash payment / cash refund | explicit `Payment.CashShiftId` = open shift **of the signed-in device** (no user check) | `AddPayment.cs:95-100, 114-117`; `RefundPayment.cs:93-103, 112-115`; `Bill.cs:645-653` |
| UPI / card / other | none stored; reports infer **device + time window** `PaidAt ∈ [OpenedAt, ClosedAt ?? now]` | `ShiftSteps.cs:282-302` |

### a.4 Day end / business day
`DayEndChecks.BlockingAsync` lists open orders, unpaid bills, open shifts, open tickets (each needs an override reason) (`DayEndChecks.cs:47-82`); `SummaryAsync` = sales (`DailySalesAsync`, by `SettledAt`), payments (`PaymentsAsync`, by `PaidAt`), non-till collections, shifts with `BusinessDay == day` (`:84-141`); snapshot JSON + pack (CSV/XLSX/PDF) stored on `BusinessDayClose` (`BusinessDayClose.cs:16-37`, `DayEndPack.cs:33-63`). `BusinessDayLockBehavior`: commands lock today **and the bill's settled day**; closed day → `DAY_CLOSED` (`BusinessDayLock.cs:31-58, 84-99`).

---

## (b) Requirement coverage

### b.1 Shift (spec item 5, shift part)
| Requirement | Status | Evidence |
|---|---|---|
| Opening float with denominations | ✓ | `CashShift.cs:20-38` |
| Collections by method | ✓ display; non-cash inferred (SHF-003) | `ShiftSteps.cs:138-215` |
| Refunds by method | ✓ but wrong after full refund (SHF-001) | `ShiftSteps.cs:309-320` |
| Pay-in / pay-out / till voucher | ✓ (not idempotent, SHF-006) | `CashMovement.cs` |
| Expected vs counted, variance + reason + approval | ✓ | `ShiftClosing.cs:57-71` |
| Non-cash reconciliation | UPI + card only (PAY-005) | `CashShift.cs:112-118` |
| Handover / close / force close / history | ✓ | `HandOverShift.cs`, `ForceCloseShift.cs`, `ListShifts.cs` |
| Blind count | ✓ | `ShiftSteps.cs:41` |
| Require active **authorised** cashier shift for any payment | ✗ — non-cash needs none; cash needs the device's shift, any user | SHF-002/003 |
| Explicit payment→shift attribution | ✗ for non-cash | SHF-003 |

### b.2 Worked expected-cash check (spec: 2000 + 5000 − 500 + 200 − 300 = 6400)
Formula in `ExpectedCash.cs:13` matches the spec (TillVouchers = 0 here).

| Case | Rows in `Payments` for the shift | `BreakdownAsync` sees (`Status == Completed`) | Expected | Drawer | Result |
|---|---|---|---|---|---|
| A. ₹500 refunded **out of** a ₹5000 cash payment | +5000 (Completed), −500 (Completed) | sales 5000, refunds 500 | 2000+5000−500+200−300 = **6400** | 6400 | ✓ |
| B. cash sales 4500 + 500 (two bills); the ₹500 bill **fully** refunded | +4500 (C), +500 (**Refunded**, `Bill.cs:438-441, 662`), −500 (C) | sales **4500**, refunds 500 | 2000+4500−500+200−300 = **5900** | 6400 | ✗ short by 500 → false "over by 500" variance |
| C. B, refund taken in a **later** shift S2 | S1: +500 now Refunded; S2: −500 | S1 live sales drop 500 after S1 closed; S2 refunds 500 | S2 correct; S1 Z-report `CashSales` silently changes | — | ✗ (SHF-004) |
UPI 8000 / card 3000: excluded from expected (method `IsCash` false) ✓, shown as `UpiCollections/CardCollections` only when paid on the same device inside the shift window (SHF-003). Existing tests cover only case A (`tests/HotelPOS.Application.Tests/Cash/ShiftTests.cs:109-146`, partial refund 100 of 525; `tests/HotelPOS.Api.Tests/ShiftReconciliationApiTests.cs:121` refunds `Math.Min(10, …)`).

### b.3 Exceptions (spec item 6)
| Exception | Behaviour | Status |
|---|---|---|
| Refund in later shift | cash refund recorded in the current device shift ✓; earlier closed shift's live report changes | SHF-001/004 |
| Refund after day-end | blocked `DAY_CLOSED` (bill's settled day is locked) — only by reopening the closed day | SHF-005 |
| Cashier changes terminal | cannot open a 2nd shift (`OpenShift.cs:126-127`) ✓; but can take cash on another device into someone else's shift | SHF-002 |
| Logs out with shift open | shift stays bound to the device; next user's cash lands in it | SHF-002 |
| Multiple cashiers | one shift per device; shared drawer not modelled | SHF-002 |
| Handover | ✓ counted cash → successor float (`HandOverShift.cs:90-131`) | ✓ |
| Payment during shift closing | `FOR SHARE` vs `FOR UPDATE` serialises; payment after close → `ShiftRequired` ✓ | ✓ |
| Duplicate refund retry | key pre-check + `[Idempotent]` ✓; new key cannot exceed refundable ✓ | ✓ |
| Partial payment recovery | lost response → same key replay ✓; correcting a wrong partial payment impossible | BIL-002 |
| Lost API response / server restart mid-payment | single txn + idempotency store (5xx not stored) ✓ | ✓ |
| Shortage / excess | variance + reason + approval ✓; no adjustment entity | SHF-007 |
| Past midnight | shift business day fixed at open ✓; reports shifted by 04:00 cut-off ✓; receipt date ignores cut-off | RPT-010 |
| Duplicate pay-out on retry | not idempotent | SHF-006 |
| Closed shift reports never silently change | ✗ (live recompute) | SHF-004 |

### b.4 Reports (spec item 7) — `HotelPOS.Infrastructure/Persistence/ReportQueries.cs`
| Report | Exists | Basis | Status |
|---|---|---|---|
| Daily / hourly / monthly sales | ✓ `:86-167` | settled bills by `SettledAt` + 04:00 shift; refunds = bill `RefundedAmount` on settle day | RPT-002 |
| Item / category / portion | ✓ `:169-195` | `LineSubtotal` pre-discount, parcel folded in price | OK (label "gross") |
| Waiter | ✓ `:270-288` | AOV on gross, per split part | RPT-009 |
| Kitchen | ✓ `:315-328` | | OK |
| Table (floor) performance / turnover | ✓ `:290-313` | order count not windowed | RPT-005 |
| Chair occupancy | ✗ | — | missing |
| AOV / covers | ✓ (covers only on SplitIndex 0) | | OK |
| Payment method | ✓ `:197-211` | `Status == Completed` filter | RPT-001 |
| Discounts | ✓ `:232-245` | | OK |
| Cancellations | ✓ `:213-230` | `JOIN Tables` (inner) | RPT-004 |
| Refunds | inside daily/payments | | partial |
| GST (GSTR-1/3B, HSN, docs, credit notes) | ✓ `Features/Gst/*` | invoices by `SettledAt` | RPT-003 |
| Shift X/Z | ✓ `ShiftSteps.cs:219-271` | live | SHF-004 |
| Day end | ✓ snapshot | mixes BusinessDay and PaidAt | RPT-008 |
| Stock / wastage | kitchen stock module (not audited here) | | — |
| Outstanding / receivables | ✗ | — | RPT-007 |
| Joined tables not double counted | ✓ one order per joined group, bills per order | | OK |
| Split / merged reconcile | ✓ for line split (`tests/HotelPOS.Api.Tests/ReconciliationApiTests.cs:37`) | | OK |
| Exports | CSV (`ReportCsv.cs`), XLSX/PDF in day-end pack and `ExportReport` | same queries | inherit RPT-001/002 |

---

## (c) Issues

### SHF-001 — A fully-refunded payment drops out of shift and payment totals while its refund still counts
- **Severity:** P0 (expected cash, X/Z, day-end and payment report wrong by the refunded amount)
- **Evidence:** full refund marks the original `PaymentRecordStatus.Refunded` (`Bill.cs:438-441`, `:662`); refund row is created `Completed` (`Bill.cs:616, 655-660`); every aggregate filters `Status == Completed`: `ShiftSteps.cs:94` (expected cash), `ShiftSteps.cs:290` (per-method rows), `ReportQueries.cs:208` (payments report, used by day-end `DayEndChecks.cs:89`).
- **Reproduction:** open shift float 2000; bill X cash 500, bill Y cash 4500; pay-in 200, pay-out 300; refund bill X 500 in full (manager approval) → X-report ExpectedCash 5900, CashCollections 4500, CashRefunds 500; drawer holds 6400 → close shows "over by 500" and demands approval. Payments report: Cash Amount 4500, Refunds 500, Net 4000 (true net 4500).
- **Root cause:** `Status` conflates "this row is refunded" with "this row is not a valid money movement".
- **Fix:** aggregate on `Status != PaymentRecordStatus.Voided` (or drop the status filter; refunds are already separate negative rows) in the three queries; keep `Refunded` purely informational. One-line changes, no migration; historical closed shifts keep their stored `ExpectedCash`.
- **Verification:** `tests/HotelPOS.Application.Tests/Cash/ShiftTests.cs` → `FullCashRefund_KeepsOriginalInSales_ExpectedEqualsDrawer` (asserts 6400 for case B); `tests/HotelPOS.Application.Tests/Reports/ReportTests.cs` → `PaymentsReport_FullRefund_NetsToZero`.

### SHF-002 — Cash is attributed to the device's open shift regardless of who takes it
- **Severity:** P1
- **Evidence:** `ShiftLocks.LockOpenShiftOfDeviceAsync` selects by `DeviceId` only (`ShiftLocks.cs:25-31`); `AddPayment.cs:96-99`, `RefundPayment.cs:93-103` use it without comparing `CashShift.CashierUserId` to the caller; `AddCashMovement` checks access by device (`ShiftSteps.cs:38-39`).
- **Reproduction:** cashier A opens shift on Counter-1, signs out (shift stays Open); cashier B signs in on Counter-1 and takes ₹2000 cash → payment `CashShiftId` = A's shift; A's close is short/over for B's actions; B has no shift and no accountability.
- **Root cause:** drawer = device; user identity not part of attribution.
- **Fix:** in `AddPayment`/`RefundPayment`/`AddCashMovement` require `shift.CashierUserId == currentUser.UserId` unless setting `SharedDrawer=true` or caller has `ShiftManage` (then audit "on behalf of"); new error `SHIFT_BELONGS_TO_OTHER_CASHIER` with "hand over / open your own shift" action. Sign-out with open shift: desktop prompt "Hand over or keep open?".
- **Verification:** `ShiftTests.cs` → `CashierB_OnCashierAsTerminal_IsRefusedCash_UnlessSharedDrawer`.

### SHF-003 — Non-cash payments: no shift required, attributed by device + time window
- **Severity:** P1
- **Evidence:** `AddPayment.cs:95-102` only cash looks up a shift; `CashShiftId` null for UPI/card (`tests/HotelPOS.Application.Tests/Cash/ShiftTests.cs:105` asserts null); `ShiftSteps.cs:289-302` matches `p.CashShiftId == null && p.DeviceId == shift.DeviceId && PaidAt ∈ [OpenedAt, ClosedAt ?? now]`.
- **Reproduction:** (1) no shift open on Counter-2, take ₹800 UPI → appears in Payments report and day-end but in **no** shift → day-end UPI ≠ Σ shift UPI, unexplained. (2) Manager settles a card bill from the back-office PC → card total lands in no cashier's reconciliation. (3) Reopen a closed shift → its window becomes open-ended and later card payments on that device are re-attributed.
- **Root cause:** spec PS3 not implemented; inference instead of a stored foreign key.
- **Fix:** stamp `CashShiftId` for every method (rename semantic to `ShiftId`, column unchanged); require an open shift of the caller for all payments (setting `RequireShiftForNonCash`, default true; exception path = manager with audit). Reports: `CashShiftId == shift.Id` for new rows; device-window fallback only where `CashShiftId IS NULL AND PaidAt < <migration date>`.
- **Verification:** `ShiftTests.cs` → `UpiPayment_WithoutShift_IsShiftRequired`, `UpiPayment_IsStampedWithShiftId`; `tests/HotelPOS.Api.Tests/ShiftReconciliationApiTests.cs` → `DayEndUpi_EqualsSumOfShiftUpi`.

### SHF-004 — Closed (Z) shift reports are recomputed live
- **Severity:** P1
- **Evidence:** `ShiftSteps.ToDtoAsync` recomputes collections/refunds for any status (`ShiftSteps.cs:134-215`); `ReportAsync` takes `CashSales`/`CashRefunds` from a live `BreakdownAsync` even when `IsFinal` (`:221, 240-241`) while `ExpectedCash` is the stored value (`:246`) — the Z report can become internally inconsistent; reopen clears the original count (`CashShift.cs:121-146`).
- **Reproduction:** close S1 (case B before refund), then fully refund one of S1's cash payments in S2 → S1 Z-report now shows lower CashSales but the old ExpectedCash/Variance.
- **Root cause:** no persisted Z snapshot.
- **Fix:** `CashShift.ClosingSnapshotJson` (text NULL) written in `Count()` with the full `ShiftReportDto` figures; `ToDtoAsync/ReportAsync` use it when `!IsOpen && snapshot != null`. Reopen moves the snapshot to `CashShiftRevision(ShiftId, Revision, SnapshotJson, Reason, ApprovedBy, At)`.
- **Verification:** `ShiftTests.cs` → `ZReport_IsUnchanged_AfterLaterRefundOfItsPayment`, `ReopenedShift_KeepsPreviousCountAsRevision`.

### SHF-005 — Refund after day-end requires reopening the closed day; refunds rewrite the sale day
- **Severity:** P1
- **Evidence:** `RefundPaymentCommand.BusinessDayScope => new(Id)` (`RefundPayment.cs:22`) → `BusinessDayLock.DaysAsync` adds the bill's `SettledAt` day (`BusinessDayLock.cs:84-99`) → `DAY_CLOSED`; sales reports subtract `Bills.RefundedAmount` on the **settlement** day (`ReportQueries.cs:94-96, 114-115`); payments report and GST credit notes use the refund's `PaidAt` (`ReportQueries.cs:207`, `GstData.cs:219, 247`).
- **Reproduction:** settle bill on 1 Dec, close day 1 Dec; on 2 Dec customer returns → refund → `DAY_CLOSED`. Manager reopens 1 Dec, refunds, closes again → 1 Dec net sales change; 2 Dec payments show −refund but 2 Dec sales don't.
- **Root cause:** refund modelled as a mutation of the original bill/day rather than an adjustment on the refund day.
- **Fix:** refund scope = today only (`BusinessDayScope.Today`); sales reports compute refunds from refund payment rows by their own `PaidAt` window (`SUM(-p.Amount) FILTER (RefundOfPaymentId IS NOT NULL)`), not `Bills.RefundedAmount`. Closed-day figures then never change; the credit note (already dated by refund day) lines up.
- **Verification:** `tests/HotelPOS.Application.Tests/Cash/DayEndTests.cs` → `RefundNextDay_AfterDayEnd_IsAllowed_AndHitsTheRefundDay`; `ReportTests.cs` → `DailySales_RefundsCountOnRefundDay` (replaces `DailySales_SplitsBillsByBusinessDay_AndNetsRefunds` `:70` expectation).

### SHF-006 — Cash movements and non-till collections are not idempotent
- **Severity:** P2
- **Evidence:** `AddCashMovementCommand(int ShiftId, AddCashMovementRequest Input)` (`AddCashMovement.cs:20`) has no key; endpoint `ShiftsController.cs:36` lacks `[Idempotent]` (only payments, refunds, request-bill, receipt copies have it); same for `DayEndController.cs:37-39`.
- **Reproduction:** pay-out ₹1500, response lost (Wi-Fi drop), user presses Save again → two pay-outs; expected cash short 1500.
- **Fix:** add `[Idempotent]` to both endpoints and send `Idempotency-Key` from desktop (`CashMovementPanelViewModel`); optional `CashMovement.IdempotencyKey uuid NULL UNIQUE`.
- **Verification:** `tests/HotelPOS.Api.Tests/CashApiTests.cs` → `PayOut_RetriedWithSameKey_IsRecordedOnce`.

### SHF-007 — Variance and reopen leave no adjustment record
- **Severity:** P2
- **Evidence:** variance is a field on the shift (`CashShift.cs:148-174`); reopen nulls it and deletes close counts (`:132-145`); previous values only in audit JSON (`ReopenShift.cs:96, 111`).
- **Fix:** `CashShiftRevision` (see SHF-004); shortage/excess posted as `CashAdjustment(ShiftId, Amount, Reason, ApprovedBy)` visible in day-end and P&L.
- **Verification:** `ShiftTests.cs` → `Shortage_CreatesAdjustment_VisibleInDayEnd`.

### SHF-008 — Close/handover ignore bills the cashier is still handling
- **Severity:** P3
- **Evidence:** `ShiftClosing.CountAsync` (`ShiftClosing.cs:22-72`) checks nothing about bills claimed by the device or partially paid in the shift.
- **Fix:** warning list (not block) of bills claimed by this device / partially paid with this shift's cash.
- **Verification:** `ShiftTests.cs` → `Close_WarnsAboutClaimedBills`.

### RPT-001 — Payments report (and day-end payment section) wrong after a full refund
- **Severity:** P0 (same root cause as SHF-001; separate fix site)
- **Evidence:** `ReportQueries.cs:197-211` (`p."Status" = Completed`); consumed by `DayEndChecks.cs:89, 110-117` and stored in the day-end snapshot/pack.
- **Reproduction:** as SHF-001 → Cash row Amount excludes the refunded original, RefundAmount includes the refund → Net understated; Σ Net ≠ Σ (GrandTotal − RefundedAmount).
- **Fix / Verification:** as SHF-001 (`ReportTests.cs` → `PaymentsReport_FullRefund_NetsToZero`, `ReconciliationApiTests.cs` add a full-refund leg).

### RPT-002 — Sales vs collections use different clocks
- **Severity:** P1
- **Evidence:** sales = settled bills by `SettledAt`, refunds on settle day (`ReportQueries.cs:86-102`); collections = payments by `PaidAt` (`:197-211`); partial payments of unsettled bills appear only in collections.
- **Reproduction:** bill partially paid ₹400 cash on D, settled D+1 with ₹600 UPI → D: sales 0, collections 400; D+1: sales 1000, collections 600. Any refund on a later day (SHF-005) moves sales of the earlier day.
- **Fix:** keep both bases but add a reconciliation block to day-end: `Collections = NetSales(today) + PartPaymentsOnUnsettled(today) − CollectionsTodayForEarlierSales + …`, plus SHF-005's refund-day basis.
- **Verification:** `ReconciliationApiTests.cs` → `PartialAcrossDays_DayEndReconciliationBalances`.

### RPT-003 — GST return dates invoices by settlement and omits unpaid invoices
- **Severity:** P1 (statutory)
- **Evidence:** `GstData.cs:118` selects `Status == Settled && SettledAt ∈ window`; invoice date `calendar.DayOf(bill.SettledAt)` (`:200`); document summary built from settled + voided only (`:257-269`); unpaid Finalized bills are only a warning (`:135-142`). Invoice number is issued at finalize with that month in it (`InvoiceNumberFormatter.cs:31`).
- **Reproduction:** finalize invoice 31 Mar (`…202603-000123`), customer pays 1 Apr → reported in April GSTR-1 dated 1 Apr; March doc series has a gap; invoice never paid (credit) never reported.
- **Root cause:** tax point taken as payment date; for a restaurant supply the invoice date governs.
- **Fix:** select `InvoiceNumber != null && Status in (Finalized, Settled) && FinalizedAt ∈ window`; date = `FinalizedAt`; voided ones as cancelled (already). Sales reconciliation check (`GstData.cs:144-157`) must then compare against a finalize-based sales query.
- **Verification:** `tests/HotelPOS.Application.Tests/Gst/GstReportTests.cs` → `InvoiceFinalizedInMarch_PaidInApril_IsInMarchReturn`, `UnpaidInvoice_IsReported`.

### RPT-004 — Cancellations report drops takeaway/delivery and misstates value
- **Severity:** P2
- **Evidence:** `JOIN "Tables" t ON t."Id" = o."TableId"` (inner) (`ReportQueries.cs:225`); `ApproxAmount = SUM(UnitPrice × Quantity)` over all items incl. modifiers-excluded, already-cancelled lines (`:223`).
- **Fix:** `LEFT JOIN "Tables"`, `COALESCE(t."Code", 'Takeaway')`; amount over items cancelled *by this cancellation* with modifier deltas.
- **Verification:** `ReportTests.cs` → `Cancellations_IncludeTakeaway`.

### RPT-005 — Floor performance "Orders" is not limited to the window
- **Severity:** P2
- **Evidence:** `LEFT JOIN "Orders" o ON o."TableId" = t."Id" AND o."Status" <> Cancelled` with no date filter; `COUNT(DISTINCT o."Id")` (`ReportQueries.cs:295, 308`).
- **Fix:** add `AND o."CreatedAt" >= FromUtc AND o."CreatedAt" < ToUtc` or count `DISTINCT b."OrderId"`.
- **Verification:** `ReportTests.cs` → `FloorPerformance_CountsOnlyWindowOrders`.

### RPT-006 — Historical documents read live master data
- **Severity:** P2 — see BIL-007 (HSN `GstData.cs:166-172`, seller header `BillSteps.cs:144-150`).

### RPT-007 — No outstanding / receivables report
- **Severity:** P2
- **Evidence:** no query over `Bills.Status in (Open, Finalized)` with balance in `IReportQueries.cs`; day-end only blocks on them (`DayEndChecks.cs:57-60`).
- **Fix:** `OutstandingAsync(asOfUtc)` → bill, invoice, table, requested/finalized time, GrandTotal, Paid, Balance, age.
- **Verification:** `ReportTests.cs` → `Outstanding_ListsPartlyPaidInvoices`.

### RPT-008 — Day-end mixes shift business day and payment time window
- **Severity:** P2
- **Evidence:** shifts `WHERE BusinessDay == day` (`DayEndChecks.cs:90-93`) vs payments `PaidAt ∈ window` (`:89`); a shift opened before 04:00 cut-off and running past it (or opened at 03:30 for the new day) contributes payments outside the window.
- **Fix:** after SHF-003, compute day-end collections as Σ of the day's shifts (by `ShiftId`) and show "payments outside any shift" separately.
- **Verification:** `DayEndTests.cs` → `ShiftAcrossCutoff_DayEndShiftsEqualPayments`.

### RPT-009 — Waiter AOV mixes gross and split parts
- **Severity:** P3
- **Evidence:** `ROUND(SUM(b."GrandTotal") / COUNT(b."Id"), 2)` (`ReportQueries.cs:276`) while NetSales nets refunds; split parts each count as an "order".
- **Fix:** `SUM(GrandTotal − RefundedAmount) / COUNT(DISTINCT b."OrderId")`.
- **Verification:** `ReportTests.cs` → `WaiterAov_CountsOrdersNotParts`.

### RPT-010 — Receipt business date and invoice period ignore the business-day cut-off
- **Severity:** P2
- **Evidence:** `BusinessDay = DateOnly.FromDateTime(bill.CreatedAt.ToLocalTime())` (`BillSteps.cs:204`) — no 04:00 cut-off; invoice period from `TimeZoneInfo.Local` (`InvoiceNumberService.cs:27`); business-day zone itself is server local (`BusinessDayCalculator.cs:53`), not configurable.
- **Reproduction:** bill requested 01:30 → receipt shows next calendar date while reports/shift put it in the previous business day.
- **Fix:** `BusinessDay = calendar.DayOf(bill.CreatedAt)` via `IBusinessDays`; add `TimeZoneId` setting (default `India Standard Time`) used by `BusinessDays.GetAsync` and `InvoiceNumberService`.
- **Verification:** `ReportTests.cs` → `ReceiptBusinessDay_AfterMidnight_IsPreviousDay`.

---

## (d) Proposed design (minimal, backward compatible)

```csharp
// Aggregation fix (SHF-001 / RPT-001): ShiftSteps.cs:94, :290; ReportQueries.cs:208
p.Status != PaymentRecordStatus.Voided            // was == Completed

// Attribution (SHF-002/003)
Task<int?> IShiftLocks.LockOpenShiftOfAsync(Guid deviceId, int userId, bool sharedDrawer, CancellationToken ct);
// AddPayment/RefundPayment: shiftId required for every method when RequireShiftForNonCash; payment.RecordInShift(shiftId)
// Setting keys: RequireShiftForNonCash (bool, true), SharedDrawer (bool, false), TimeZoneId (string)

// Snapshot (SHF-004/007)
public string? CashShift.ClosingSnapshotJson { get; private set; }   // text NULL
public sealed class CashShiftRevision { int ShiftId; int Revision; string SnapshotJson; string Reason; int? ApprovedBy; DateTime At; }
public sealed class CashAdjustment   { int ShiftId; decimal Amount; string Reason; int? ApprovedBy; DateTime At; }

// Refund day (SHF-005 / RPT-002)
RefundPaymentCommand.BusinessDayScope => BusinessDayScope.Today;
// DailySales/Hourly/Monthly: Refunds = SUM(-p."Amount") over refund rows by p."PaidAt" in window (LEFT JOIN LATERAL)

// Idempotency (SHF-006)
[Idempotent] on POST /api/shifts/{id}/movements and POST /api/day-end/{day}/collections

// GST (RPT-003)
bills: InvoiceNumber != null && Status in (Finalized, Settled) && FinalizedAt in window; date = FinalizedAt

// Reports
Task<IReadOnlyList<OutstandingBillRowDto>> IReportQueries.OutstandingAsync(DateTime asOfUtc, CancellationToken ct);
```
Migration: `CashShifts.ClosingSnapshotJson text NULL`; tables `CashShiftRevisions`, `CashAdjustments`; optional `CashMovements.IdempotencyKey uuid NULL UNIQUE`. Legacy rows: device-window fallback kept only for `CashShiftId IS NULL AND PaidAt < cutover`.

---

## (e) Existing tests and gaps

| Area | Existing | Gap |
|---|---|---|
| Expected cash | Application.Tests `Cash/ShiftTests.cs:109-146` (partial refund only) | **full refund (case B)**, refund in later shift, other cashier on device |
| Shift API | Api.Tests `ShiftReconciliationApiTests.cs:29-160` (mixed cash/UPI/card, partial UPI refund, UPI/card variance), `CashApiTests.cs` | non-cash without shift; Z report stability; idempotent pay-out |
| Domain | Domain.Tests `Cash/CashShiftTests.cs`, `BusinessDayTests.cs` | revision/adjustment |
| Day end | Application.Tests `Cash/DayEndTests.cs`, Api.Tests `DayEndApiTests.cs`, `FullBusinessDayScenarioTests.cs` | refund after day-end; shift across cut-off; Σ shifts = payments |
| Reports | Application.Tests `Reports/ReportTests.cs` (daily by business day `:70`, P&L, payments `:247-260` partial refund) | full refund in payments report; cancellations takeaway; floor window; outstanding |
| Reconciliation | Api.Tests `ReconciliationApiTests.cs:37` (split + three-way + ₹10 refund) | full refund; partial across days |
| GST | Application.Tests `Gst/GstReportTests.cs`, `PeriodCloseTests.cs`; Api.Tests `GstApiTests.cs` | finalize-month vs settle-month; unpaid invoice; IGST print parity |

---

## Business decisions needed
1. **Drawer model:** one drawer per terminal shared by whoever signs in, or per-cashier accountability (recommended, spec PS3)?
2. **Shift for non-cash:** require an open shift for UPI/card/other payments (recommended) and who may override?
3. **Refund after day-end:** post as an adjustment on the refund day (recommended) or require day reopen (current)?
4. **Sales recognition date for reports:** invoice (finalize) date, settlement date (current) or payment date? GST must use invoice date.
5. **Variance threshold & approvals:** keep ₹100 variance / ₹1000 pay-out limits? Should shortages post to an expense/adjustment ledger?
6. **Blind count** default on or off?
7. **Business-day cut-off and timezone:** keep 04:00 server-local, or configure explicit IST?
8. **Outstanding invoices at day end:** allowed to carry over (credit/house account) or must be settled/voided?
