# 16 — Billing, GST & Payment Audit (cashier workspace, bills, invoices, payments)

Read-only source audit, branch `feature/enterprise-restaurant-pos-final` @ 6e770eb, 2026-12-02. Paths are relative to `Restaurant_Pos/src/` unless prefixed `tests/`. Nothing was built or run; every "Confirmed" finding is traced in code. Cash-shift, exceptions and report reconciliation are in `17_CASH_SHIFT_RECONCILIATION.md`.

---

## (a) Current implementation

### a.1 Bill state machine (`HotelPOS.Domain/Billing/Bill.cs`)

```
RequestBill ─► Open ──FinalizeAsync (invoice no.)──► Finalized ──payments ≥ GrandTotal──► Settled ──Refund──► Settled (PaymentStatus Refunded when full)
               │  ▲                                     │
               │  └─ Reopen (Open: no approval) ─► Voided│ Reopen (approval) / Void (approval) ─► Voided   (both only when PaidAmount == 0)
               └─ SplitOff (Open, unpaid only)
```
| Transition | Code | Guard |
|---|---|---|
| Create (snapshot of order lines) | `Bill.cs:20-42`, `RequestBill.cs:79-125` | order must be Served/Ready, or any kitchen-band status for non-dine-in or `AllowBillBeforeReady` (`Order.cs:292-307`) |
| Claim / release | `Bill.cs:107-138`; `ClaimBill.cs`, `ReleaseBill.cs`; TTL `BillingLimits.ClaimMinutes = 5`; desktop heartbeat `BillDetailViewModel.cs:1286-1300`; server sweep `ReleaseExpiredBillClaims.cs` | device-scoped holder; manager override audited |
| Discount | `Bill.cs:206-232` | `EnsureOpen` |
| Split | `Bill.cs:143-198`, `SplitBill.cs:59-112` | Open, `PaidAmount == 0`, whole lines only |
| Finalize (invoice number) | `BillWorkflow.cs:127-164` → `Bill.cs:308-318`; number from `InvoiceNumberService.cs:17-39` (row-locked upsert, gap-free in txn) | Open only; also implicit on first payment (`AddPayment.cs:107-110`) |
| Payment | `Bill.cs:320-392` | must be Finalized; cash may over-tender (change = tendered − applied, `:356-366`); non-cash ≤ balance (`:369-377`) |
| Settle | `Bill.cs:454-461`, `BillWorkflow.cs:166-230` | PaidAmount ≥ GrandTotal |
| Reopen | `Bill.cs:408-412`, `ReopenBill.cs:75-136` | pending + `PaidAmount == 0`; approval only if Finalized (`ReopenBill.cs:82-89`) |
| Void | `Bill.cs:394-406`, `VoidBill.cs:84-160` | Finalized only, `PaidAmount == 0`, reason required (`VoidBill.cs:33`) |
| Refund | `Bill.cs:414-449`, `RefundPayment.cs:79-139` | **Settled only** (`Bill.cs:416`), ≤ refundable per payment, reason, approval |

Concurrency: every mutating bill command goes through `BillWorkflow.RunAsync` (`BillWorkflow.cs:67-125`) — claim check (`:83-86`), client `RowVersion` check (`:88-91`), EF xmin concurrency (`:119-122`). Order lines are frozen after bill request: `Order.AppendBatch` requires kitchen band (`Order.cs:256-263`), `CancelOrderItem.cs:79-81` returns `OrderLocked` → "reopen the bill". So a waiter cannot append while the cashier has the bill; the stale-total case is prevented by design.

### a.2 Calculation pipeline (server-only)
1. **Price/portion/parcel** — `OrderItemFactory.cs:128-153`: price from portion or menu (never client); parcel packaging folded into `UnitPrice` (`:135-143`) so it is taxed at the item's rate; `PackagingCharge` kept for display (`BillSteps.cs:151-152`).
2. **Snapshot** — `RequestBill.cs:107-124` copies name, qty, unit price, Σ modifier deltas, `TaxRatePercent`, seat, portion, parcel into `BillItem` (`Bill.cs:517-592`). Not snapshotted: HSN/SAC, seller name/address/GSTIN (see BIL-007).
3. **Totals** — `BillCalculator.Calculate` (`BillCalculator.cs:53-86`): line subtotal = (unit + modifiers) × qty; one bill-level discount (`%` or fixed, capped at subtotal, `:88-101`) pro-rated by line, remainder on last valued line (`:60-71`); tax per line on (subtotal − share) at the line's own rate (`:76-78`) — multi-rate supported; optional round-off to ₹1 `MidpointRounding.AwayFromZero` (`:84`, setting `RoundOffTotals` default true).
4. **Tax display** — `BillTaxBreakup.cs:9-33`: per rate group, CGST = round(tax/2), SGST = remainder (setting `TaxSplitDisplay`, seed `CGST_SGST`). Never IGST (BIL-006).
5. **GST classification** — `Bill.StampGst` (`Bill.cs:301-306`) at finalize via `GstSettings.StampAsync` (`BillWorkflow.cs:146`).

### a.3 Payment pipeline
`AddPaymentHandler` (`AddPayment.cs:76-151`): key pre-check (`:79-82`) + `[Idempotent]` middleware (`HotelPOS.Api/Common/IdempotencyMiddleware.cs:28-93`, route+body hash, `REQUEST_IN_PROGRESS` while running, 5xx not stored) + unique index `Payments.IdempotencyKey` (`BillingConfigurations.cs:123`). Cash requires the **device's** open shift, share-locked (`AddPayment.cs:95-100`, `ShiftLocks.cs:25-31`); non-cash has no shift (`Payment.CashShiftId` null, `Bill.cs:640-641`). Desktop keeps key+request until a definitive answer (`PaymentViewModel.cs:68-78`, `BillDetailViewModel.cs:1012-1040`) and disables double submit with `IsBusy` (`:990-995`).

### a.4 Cashier workspace (desktop) — `Modules/Billing/CashierWorkspaceView.xaml` + `CashierWorkspaceViewModel.cs`
Three panes: queue 400 | bill * (min 420) | payment 340 (`CashierWorkspaceView.xaml:29-35`), width tiers in `CashierWorkspaceView.xaml.cs:56-64`; Pay/Confirm button pinned in an `Auto` row outside the scroller (`Themes/Cashier.xaml:358-366, 545`) so payment controls stay on screen. Queue chips All/Waiting/Invoiced/Partly paid/Paid + channel chips (`CashierWorkspaceViewModel.cs:103-120`), live refresh via hub + 60 s poll. Hotkeys F2–F9 (`CashierWorkspaceView.xaml:16-25`).

**Android: no cashier surface.** `HotelPOS.Client.Shared/Pages` contains only `Waiter/*` and `Kitchen/*`; no payment, shift or closed-bill page exists (BIL-010).

---

## (b) Requirement coverage

### b.1 Cashier workspace (spec item 1)
| Spec destination / capability | Desktop | Android | Evidence |
|---|---|---|---|
| New Order / Dine-in | via Tables module | waiter flow only | `ModuleRegistry.cs:87-88` |
| Quick Bill (counter sale, no table) | **Missing** (Takeaway = order + KOT + bill) | Missing | — |
| Takeaway, multiple simultaneous | Yes (each its own order, `BillOnSend`) | No pay | `ModuleRegistry.cs:89-91`, `OrderBuilderViewModel.cs:416, 900, 945-958` |
| Active Orders | My Orders (cashier) / Orders (mgmt only) | — | `ModuleRegistry.cs:95-98` |
| Held Orders | **Missing** (only client-side drafts `LocalDraftStore`) | — | — |
| Continue existing / joined-table order | via Tables → order builder | waiter | — |
| Pending Bills / Partially Paid | Billing chips Waiting/Invoiced/Partly paid | — | `CashierWorkspaceViewModel.cs:393-400` |
| Closed Bills / Refunds | Closed Bills (reprint, refund) + Billing "Paid" chip | — | `ModuleRegistry.cs:107-108` |
| Cash Shift | shift bar + Cashier home; Shifts screen is management-only | — | `ModuleRegistry.cs:110-111, 186` |
| Items not needing kitchen | **Missing** — `MenuItem.PreparationStationId` is a non-null int (`HotelPOS.Domain/Menu/MenuItem.cs:36`) | — | BIL-009 |
| Pay-before-prep with same KOT rules | **Broken** — payment closes open KOTs | — | BIL-001 |
| Three-pane adaptive, payment controls never off-screen | Yes | n/a | a.4 |
| Overlapping nav | Cashier home ↔ Billing (both "pending bills"); Billing "Paid" chip ↔ Closed Bills; Takeaway nav ↔ Tables "New takeaway" (`TableMapView.xaml:85`) | — | BIL-011 |

### b.2 Scenarios (spec item 2)
| Scenario | Status | Evidence |
|---|---|---|
| Multiple counter customers / queue | OK | queue + per-order bills |
| Hold | Missing (BIL-011) | — |
| Change before payment | OK but heavy: Reopen voids bill, new bill number; finalized needs approval | `ReopenBill.cs:82-117` |
| Waiter appends while cashier views (stale total) | OK — append/cancel refused after request; RowVersion on every payment | `Order.cs:256-263`, `BillWorkflow.cs:88-91` |
| Claim / second cashier / owner disconnects / expiry | OK — device claim, 5-min TTL, heartbeat, sweep, manager override | `Bill.cs:107-130`, `ClaimBill.cs:64-96` |
| Wrong bill opened | No confirmation; label + amount only (P3) | — |
| Method change after partial pay | **Impossible** (BIL-002) | `Bill.cs:416, 465` |
| Partial pay | OK (`PartiallyPaid`) | `Bill.cs:386-389` |
| Split | Lines only; no qty/equal/amount split (BIL-004) | `Bill.cs:143-198` |
| Combined billing (two orders → one bill) | Only by `MergeOrders` before bill request | `MergeOrders.cs:83-88` (BIL-012) |
| Cash > due with change | OK | `Bill.cs:356-366`; test `ShiftTests.cs:117,134` |
| Non-cash failure | Manual only; no gateway, no pending state (PAY-003) | — |
| Payment ok + print fail | Partial (PAY-004) | `BillDetailViewModel.cs:1049`, `DocumentPrinter.cs:105-106` |
| Duplicate Pay clicks / lost response / restart | OK (IsBusy + key + middleware + unique index + txn) | a.3 |

### b.3 Server totals (spec item 3)
| Requirement | Status |
|---|---|
| Portion/qty/modifiers/packaging from server | OK (a.2) |
| Configurable multi-rate tax, CGST+SGST | OK per line; IGST never printed (BIL-006); no cess |
| % / fixed bill discount, manager-approved | OK; approval threshold `MaxCashierDiscountPercent` (`ApplyBillDiscount.cs:96-109`) |
| Item-level discount | **Missing** (BIL-005) |
| Rounding | OK, per bill |
| Pre-payment bill vs invoice | OK: Open bill has no invoice number ("Pre-payment Bill #n", `TableDetailsPage.razor:201`); number issued at Finalize/first payment |
| Invoice timing per GST | Number at finalize ✓; GSTR-1 dates/periods by **settlement** ✗ (RPT-003 in doc 17) |
| Snapshots (price, tax rate, name, discount) | OK; HSN and seller identity live (BIL-007) |
| Split equal/chair/group/items/qty | chair/seat ✓ (`RequestBill.cs:180-219`), items ✓, equal/qty ✗ |
| Parts reconcile exactly to payable | Fixed discount shared exactly (`Bill.cs:186-191`); per-part round-off and per-part % rounding can drift (BIL-004) |
| Mixed payment ≠ separate bills | OK (multiple payments on one bill) |
| Refunds / voids / corrections | Refund only after full settlement; no payment void (BIL-002) |

### b.4 Reopen (spec item 4) — **suspected bug NOT confirmed**
`ReopenBill.cs:113-117`: `bill.Reopen` → `order.ReopenFromBill()` sets order `Served` (`Order.cs:320-329`) → `KitchenSync.Recompute` re-derives from tickets (`KitchenSync.cs:36-51`, `OrderStatusDeriver` `KitchenOrder.cs:195-220`): Preparing tickets → order Preparing, Ready → Ready, all Completed → Served. **Tickets are never modified on reopen.** The actual ticket-closing bug is on *settle* (BIL-001). Reason optional on reopen of an invoiced bill (BIL-003). Settled bills cannot be reopened (`Bill.cs:410` → `EnsurePending`). ✓

### b.5 Payments (spec item 5, non-shift)
Manual external UPI/card vs verified gateway: **not distinguished** — `PaymentMethod` has only `Code`, `RequiresReference`, `IsActive` (`PaymentMethod.cs:18-27`); `PaymentRecordStatus.Voided` exists but is never set. Shift attribution: see doc 17 (SHF-002/003).

---

## (c) Issues

### BIL-001 — Settling a bill force-completes every open kitchen ticket (pay-before-prep food never cooked)
- **Severity:** P0 (customer paid, order disappears from KDS, order marked Completed)
- **Evidence:** `BillWorkflow.cs:199-209` (`order.MarkPaid(); order.Close(now)` when `AutoCloseOnFullPayment` (seed true, `DbSeeder.cs:60`); then `ticket.CloseOnSettle` for every `IsOpen` ticket); `KitchenOrder.cs:114-124` sets `Completed` from any open status; KDS/dashboard count only statuses 1-4 (`ReportQueries.cs:32`). Takeaway bills on send: `OrderBuilderViewModel.cs:416, 900, 945-958`; non-dine-in may request a bill in any kitchen-band status (`Order.cs:294-295`).
- **Reproduction:** Desktop → Takeaway → add item → Send (order Submitted, ticket New, bill requested) → Billing → pay cash in full → kitchen display: ticket gone (Completed), order Completed. Same for dine-in with `AllowBillBeforeReady=true`.
- **Root cause:** settle treats "paid" as "handed over"; no distinction between payment completion and fulfilment (spec TC8).
- **Fix:** in `SettleAsync` close only tickets with `Status == Ready` (handed over), or none; call `order.MarkPaid()` but defer `order.Close` until `OrderStatusDeriver` yields Served (hook in the kitchen complete/pickup handler: `if (order.Status == Paid && allTicketsClosed) order.Close(now)`). Table release for takeaway is unaffected (no table). Keep `CloseOnSettle` for dine-in only when all tickets are Ready/Completed.
- **Verification:** `tests/HotelPOS.Application.Tests/Billing/BillingTests.cs` → new `TakeawayPaidBeforePrep_KeepsTicketsOpen_AndClosesOrderWhenServed`; `tests/HotelPOS.Api.Tests/KitchenApiTests.cs` → `PaidTakeaway_StillOnKitchenQueue`.

### BIL-002 — A partially-paid bill cannot be corrected, voided or refunded
- **Severity:** P1
- **Evidence:** `Bill.Refund` requires `Status == Settled` (`Bill.cs:416-419`); `Reopen`/`Void` → `CancelUnpaid` throws when `PaidAmount > 0` (`Bill.cs:463-468`), message says "Refund them instead"; split void refused if any part paid (`VoidBill.cs:101-105`); no payment-void operation (`PaymentRecordStatus.Voided` unused).
- **Reproduction:** Finalize ₹1000 bill → record ₹400 as UPI by mistake (should be cash) → try Refund: "Only a settled bill can be refunded"; try Reopen/Void: "Payments were already taken…". Bill stays Finalized/PartiallyPaid; Day End lists it as Unpaid (override needed).
- **Root cause:** refund modelled only as post-settlement; no reversal of a payment on an open invoice.
- **Fix:** allow `Bill.Refund` when `Status is Finalized or Settled`; add `Bill.ReversePayment(int paymentId, string reason, int approvedBy, Guid key, DateTime now)` creating a negative row (`RefundOfPaymentId`, new `IsReversal` flag) in the *current* shift and decrementing `PaidAmount`; after reversal to 0 the bill can be reopened/voided. Approval action `PaymentReverse`.
- **Verification:** `tests/HotelPOS.Domain.Tests/Billing/BillTests.cs` → `PartiallyPaidBill_PaymentCanBeReversed_ThenVoided`; `tests/HotelPOS.Application.Tests/Billing/BillingTests.cs` → `WrongMethodOnPartialPayment_IsReversedAndRetaken`.

### BIL-003 — Reopening an invoiced bill does not require a reason
- **Severity:** P2
- **Evidence:** `ReopenBill.cs:32-34` (Reason only `MaximumLength`); `:113` defaults to `"Reopened for changes"`; approval only when Finalized (`:82-89`).
- **Reproduction:** POST reopen on a Finalized bill with approval, no reason → 200; audit shows default text; invoice cancelled in GSTR-1 doc summary without a real reason.
- **Fix:** `RuleFor(x => x.Reason).NotEmpty().When(bill is Finalized)` — do it in `prepare` (bill status known there): return `AppErrors.Validation("reason", …)` if Finalized and blank.
- **Verification:** `BillingTests.cs` → `ReopenInvoicedBill_WithoutReason_IsRejected`.

### BIL-004 — Split only moves whole lines; parts can drift from the original payable
- **Severity:** P1 (two guests sharing one dish / equal split impossible)
- **Evidence:** `Bill.SplitOff` moves `BillItem` rows by id (`Bill.cs:151-160, 193-194`); `SplitBillRequest.Parts[].BillItemIds` only; each part recalculated with its own round-off (`Bill.cs:195-196`) and own % rounding.
- **Reproduction:** Bill: 1 × Biryani ₹250 + 3 × Naan; ask "split equally in 2" or "Naan 2/1" → no API; split items with round-off on: e.g. parts ₹136.50/₹136.50 → each rounds to ₹137 → total ₹274 vs original ₹273.
- **Root cause:** split implemented as line partition; no quantity split; round-off per invoice.
- **Fix:** (1) `SplitPartDto.Lines: [{ BillItemId, Quantity }]` — `BillItem.SplitQuantity(int qty)` producing a sibling line (same snapshot, qty moved); (2) equal / amount split = payment plan on one bill (UI computes amounts, server already supports partial payments) — no new invoice; (3) document round-off per invoice as policy (each part is a separate tax invoice) or set `RoundOff=false` on parts and put the rounding on the last part.
- **Verification:** `tests/HotelPOS.Domain.Tests/Billing/BillSplitTests.cs` → `SplitByQuantity_MovesTwoOfThree`, `SplitParts_SumToOriginalGrandTotal_WithRoundOff`.

### BIL-005 — Only one bill-level discount; predefined discounts bypass the cashier cap
- **Severity:** P2
- **Evidence:** single `DiscountType/Value` on `Bill` (`Bill.cs:62-67`), calculator takes one `BillDiscountInput` (`BillCalculator.cs:53`); predefined discount approval only from `RequiresApproval` (`ApplyBillDiscount.cs:91`) — a 50 % predefined discount without that flag needs no approval while a manual 11 % does (`:96-99`).
- **Fix:** add `BillItem.ItemDiscountAmount` (+ reason, approvedBy) applied before bill discount in `BillCalculator`; apply the `MaxCashierDiscountPercent` check to predefined discounts too (`needsApproval = predefined.RequiresApproval || percentOf > limit`).
- **Verification:** `BillCalculatorTests.cs` → `ItemDiscount_ThenBillDiscount_TaxOnNet`; `BillingTests.cs` → `PredefinedDiscountAboveCap_NeedsApproval`.

### BIL-006 — Invoice never shows IGST; GSTR-1 does
- **Severity:** P2 (edge: place of supply ≠ restaurant state)
- **Evidence:** `BillTaxBreakup.For(items, splitDisplay)` has no inter-state input (`BillTaxBreakup.cs:9-33`); `PrintDocuments.cs:534-560` always CGST/SGST halves; return uses `GstSplit.Of(tax, inter)` (`GstData.cs:196, 208`).
- **Reproduction:** Set PlaceOfSupply = another state on a bill (`SetBillCustomer`), finalize, print → CGST+SGST; GSTR-1 JSON → IGST.
- **Fix:** `BillTaxBreakup.For(items, splitDisplay, bool interState)` → single "IGST r%" row when `bill.SupplyType`/`GstSupply.IsInterState` says so; pass from `BillSteps.DetailAsync` and `PrintDocuments.TaxRows/TaxRates`.
- **Verification:** `tests/HotelPOS.Application.Tests/Gst/GstReportTests.cs` → `InterStateInvoice_PrintsIgst_AndMatchesReturn`.

### BIL-007 — Seller identity and HSN are read live, not snapshotted
- **Severity:** P2
- **Evidence:** restaurant name/address/GSTIN read from Settings on every detail/print (`BillSteps.cs:144-150, 205-209`); HSN joined from current `MenuItems.HsnSac` (`GstData.cs:166-172`); `BillItem` has no HSN field (`Bill.cs:540-567`).
- **Reproduction:** Settle a bill; change GSTIN/address or an item's HSN; reprint → new values on the old invoice; regenerate last month's HSN summary → changed.
- **Fix:** `Bill.SellerSnapshotJson` (nullable text; name, address, GSTIN, state) stamped in `FinalizeAsync`; `BillItem.HsnSac` (nullable varchar(10)) copied at `RequestBill`; readers fall back to live values when null (old rows).
- **Verification:** `PrePaymentBillingAndIdempotencyApiTests.cs` → `Reprint_AfterGstinChange_ShowsOriginalSeller`; `GstReportTests.cs` → `HsnSummary_UsesSnapshottedHsn`.

### BIL-008 — Invoice period uses server local time and calendar year
- **Severity:** P3
- **Evidence:** `InvoiceNumberService.cs:27-28` (`TimeZoneInfo.Local`), `InvoiceNumberFormatter.cs:11-16` ("Yearly" = January reset). Numbers stay unique (yyyyMM embedded) but the sequence restarts mid-financial-year and follows the server's clock zone, not the configured business-day zone (`BusinessDayCalculator.Zone`).
- **Fix:** use `IBusinessDays` zone; add policy `"FINANCIAL_YEAR"` (period key = FY start year, April).
- **Verification:** `tests/HotelPOS.Domain.Tests/Billing/BillTests.cs` → `InvoicePeriod_FinancialYear_ResetsInApril`.

### BIL-009 — No "no-kitchen" items
- **Severity:** P2
- **Evidence:** `MenuItem.PreparationStationId` non-nullable (`HotelPOS.Domain/Menu/MenuItem.cs:36`); every sent line goes to a ticket (`KitchenSync.cs:166-197`).
- **Fix:** `MenuItem.RequiresPreparation` (bool, default true); `TicketFactory` skips such lines and marks them Served at submit.
- **Verification:** `KitchenApiTests.cs` → `BottledWater_CreatesNoTicket_AndCanBeBilledImmediately`.

### BIL-010 — Android has no cashier workspace
- **Severity:** P1 (spec requires desktop + Android cashier)
- **Evidence:** `HotelPOS.Client.Shared/Pages/` = `Kitchen/*`, `Waiter/*`, Home/SignIn/Settings; only waiter "Request bill"/"Preview / Print bill" (`TableDetailsPage.razor:292-300, 975-985`). No API client calls for payments/shifts in Client.Shared.
- **Fix:** add `Pages/Cashier/{QueuePage,BillPage,PaymentSheet,ShiftPage}.razor` reusing existing endpoints (`/api/billing/*`, `/api/shifts/*`) with the same idempotency headers; or record the business decision that Android is waiter/kitchen-only.
- **Verification:** `tests/HotelPOS.Client.Tests` → `CashierPaymentSheet_SendsIdempotencyKey_AndKeepsItOnRetry`.

### BIL-011 — Cashier workspace missing destinations; overlapping navigation
- **Severity:** P2
- **Evidence:** cashier nav = Cashier home, Tables, Takeaway, Reservations, My Orders, Billing, Closed Bills, Customers, Print Log (`ModuleRegistry.cs:84-108, 134, 154`); queue chips (`CashierWorkspaceViewModel.cs:103-110`) — no Quick Bill, Held, Refunds view; pending bills appear in both Cashier home (`CashierHomeViewModel.cs:118`) and Billing; paid bills in both Billing "Paid" chip and Closed Bills.
- **Fix:** Billing workspace header actions: `New order` (dine-in/takeaway picker), `Held` chip (server-side Draft orders: `Order.Status == Draft` already exists, `Order.cs:220-233`), `Refunds` chip (settled bills with refundable payments); drop Paid chip or Closed Bills; Cashier home links into Billing chips instead of listing bills.
- **Verification:** `tests/HotelPOS.Desktop.Tests/NavigationGroupTests.cs` → `Cashier_HasNoDuplicatePendingBillDestinations`.

### BIL-012 — Combined billing of separate orders impossible once any bill is requested
- **Severity:** P2
- **Evidence:** `Bill.OrderId` single (`Bill.cs:53`); `MergeOrders.cs:83-88` refuses BillRequested/Billed orders.
- **Fix:** document flow "reopen bill(s) → merge orders → request bill"; or allow MergeOrders when source/target bills are Open & unpaid by auto-reopening them inside the merge transaction.
- **Verification:** `OrdersApiTests.cs` → `MergeTwoOrders_AfterBillRequested_ReopensAndCombines`.

### PAY-001 — Non-cash payments need no shift and carry no shift id
- **Severity:** P1 — detailed as SHF-003 in doc 17 (`AddPayment.cs:95-102`, `ShiftSteps.cs:289-302`).

### PAY-002 — Cash goes to the device's shift whoever is signed in
- **Severity:** P1 — detailed as SHF-002 in doc 17 (`ShiftLocks.cs:25-31`).

### PAY-003 — Manual UPI/card indistinguishable from verified gateway payments
- **Severity:** P2
- **Evidence:** `PaymentMethod.cs:18-27` (no source/verification); `Payment` always `Completed` at creation (`Bill.cs:616`); reference optional unless `RequiresReference`.
- **Fix:** `PaymentMethod.Verification` enum {Manual, Gateway} + `Payment.VerificationStatus` {NotApplicable, Pending, Verified, Failed} + `Payment.ExternalTxnId`; only `Verified`/`NotApplicable` count toward `PaidAmount`. Until a gateway exists: label method "manual — confirm on terminal/app" and require reference for UPI/Card by seed.
- **Verification:** `PaymentMethodTests.cs` → `ManualUpi_RequiresReference_ByDefault`.

### PAY-004 — "Payment successful — receipt not printed" is not a first-class state
- **Severity:** P2
- **Evidence:** after a payment the desktop calls `AutoPrintAsync` (`BillDetailViewModel.cs:1049`), which silently returns when no profile (`DocumentPrinter.cs:105-106` → `quietWhenUnconfigured: true`, `:70-81`); queue failures surface only via print notifications / Print Log; Done panel always says "Paid" (`BillDetailViewModel.cs:1059-1063`). Reprint is logged and never re-charges or re-numbers (`DocumentPrinter.cs:108-126`) ✓.
- **Fix:** `IDocumentPrinter.AutoPrintAsync` returns `PrintOutcome {Queued, NotConfigured, Failed}`; Done panel shows banner "Payment successful — receipt not printed" with Reprint button when outcome ≠ Queued or the queue reports failure for that job id.
- **Verification:** `tests/HotelPOS.Desktop.Tests/Billing/BillingViewModelTests.cs` → `PaymentDone_PrinterMissing_ShowsReceiptNotPrintedBanner`.

### PAY-005 — Non-cash reconciliation hard-codes UPI and CARD
- **Severity:** P3
- **Evidence:** `ShiftSteps.cs:156-161` buckets by `PaymentMethodCodes.Upi/Card`; others → "Other"; `CashShift.RecordNonCashReconciliation` takes only UPI/card (`CashShift.cs:112-118`).
- **Fix:** `CashShiftMethodCount (ShiftId, PaymentMethodId, Expected, Counted)` table; generic per-method reconciliation.
- **Verification:** `ShiftTests.cs` → `CustomWalletMethod_IsReconciledAtClose`.

---

## (d) Proposed design (minimal, backward compatible)

```csharp
// Domain/Billing/Bill.cs
public Payment ReversePayment(int paymentId, string reason, int approvedBy, int userId, Guid? deviceId, Guid key, DateTime nowUtc); // Finalized only
public Payment Refund(...)  // allow Status is Finalized or Settled
public Bill SplitOff(IReadOnlyCollection<(int BillItemId, int Quantity)> lines, int splitIndex, bool roundOff); // old overload maps qty = full
// Domain/Billing/BillItem
public int? HsnSac;           // snapshot, nullable for old rows
internal BillItem SplitQuantity(int quantity);
// Domain/Billing/Bill
public string? SellerSnapshotJson;   // stamped at FinalizeAsync
// Domain/Menu/MenuItem
public bool RequiresPreparation { get; private set; } = true;
// Application/Features/Billing/BillTaxBreakup
public static IReadOnlyList<TaxBreakupDto> For(IEnumerable<BillItem> items, string? splitDisplay, bool interState);
// Application/Features/Billing/BillWorkflow.SettleAsync
//   order.MarkPaid(); close order + tickets only when OrderStatusDeriver.Derive(tickets) == Served (or no live tickets)
// Desktop/Services/Printing
public enum PrintOutcome { Queued, NotConfigured, Failed }
Task<PrintOutcome> AutoPrintAsync(PrintDocumentType type, int entityId);
```
Migrations: `Bills.SellerSnapshotJson text NULL`, `BillItems.HsnSac varchar(10) NULL`, `MenuItems.RequiresPreparation bool NOT NULL DEFAULT true`, `Payments.IsReversal bool NOT NULL DEFAULT false`, `PaymentMethods.Verification int NOT NULL DEFAULT 0`. No existing column changes.

---

## (e) Existing tests and gaps

| Area | Existing (project → file) | Gap |
|---|---|---|
| Calculator | Domain.Tests `Billing/BillCalculatorTests.cs`, `BillCalculatorInvariantTests.cs` (randomised) | item discount; inter-state breakup |
| Bill state | Domain.Tests `Billing/BillTests.cs`, `BillSplitTests.cs` | partial-paid reversal; qty split; parts sum with round-off |
| Workflow | Application.Tests `Billing/BillingTests.cs` (claim/expiry/override `:80,:108`, split payment `:194`, reopen `:339`, void `:376`, refund `:420`) | **settle closes open KOT (BIL-001)**; reopen without reason; predefined discount cap |
| API | Api.Tests `PrePaymentBillingAndIdempotencyApiTests.cs` (request-bill idempotency, restart), `SplitBillApiTests.cs`, `ReconciliationApiTests.cs`, `ShiftReconciliationApiTests.cs` | takeaway pay-before-prep on KDS; concurrent duplicate AddPayment with same key (only request-bill is covered) |
| Desktop | Desktop.Tests `Billing/BillingViewModelTests.cs` | receipt-not-printed banner; workspace nav duplication |
| Android | none for cashier | entire surface |

---

## Business decisions needed
1. **Invoice timing:** issue the tax-invoice number at "Print bill/Finalize" (current) or only at first payment? Determines whether walk-outs create cancelled invoices.
2. **Kitchen vs payment:** after payment should open KOTs stay open until handed over (recommended) — for dine-in too?
3. **Partial-payment correction:** who may reverse a payment on an unsettled invoice, and must cash reversals hit the current shift?
4. **Split rounding:** each split part is its own invoice with its own round-off (current) or no round-off on parts?
5. **Discount policy:** allow item + bill discount stacking? Should predefined discounts obey the cashier % cap?
6. **Invoice numbering reset:** calendar year (current), financial year (Apr–Mar) or never?
7. **Inter-state supply:** allow place-of-supply override at all (restaurant service is normally intra-state)? If yes, invoices must print IGST.
8. **Packaging charge tax:** folded into item price at item rate (current, composite supply) — confirm with the CA.
9. **Android scope:** is Android expected to take payments / run shifts, or waiter+kitchen only?
10. **Quick Bill:** counter sale without KOT (retail items) wanted?
