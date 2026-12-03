# Phase 9 notes - Cashier ordering and billing workspace (code-only, untested)

Branch `feature/p9` (worktree `HotelPOS-p9`). Resumed after a stopped agent; merged `feature/enterprise-restaurant-pos-final` (Phases 7 + 8, head d0c2d9c) in `c93f8e3` (no conflicts).
Build only: no tests written or run, no EF migration created. Whole solution (`HotelPOS.sln`, five test projects included) builds with 0 errors (`p9-build.log`).

## Commits (oldest first)
- 402d06e menu: `MenuItem.RequiresPreparation` - no-kitchen items make no ticket, an all-no-kitchen order is served at once (BIL-009, BD-18) [earlier agent]
- bae8563 billing: `Payment.ReceiptPrintStatus` + `POST api/billing/payments/{id}/receipt-print` (PAY-004), `CombineBillsCommand` + `POST api/billing/combine` (BIL-012), no-kitchen order message in the builder [earlier agent]
- c93f8e3 merge of Phases 7 and 8
- 9d3ee45 `GET api/cashier/workspace` (active orders, held orders, counter tickets) - contracts, query, controller, authorization-matrix lines (BIL-011)
- 5e285d4 desktop: `ReceiptPrintReporter` (print queue outcome -> server), "Payment successful - receipt not printed" banner + Reprint, "Bill changed - review the new total" message on Pay/other bill actions (CA4), `ICashierWorkspaceApi`
- 25ff56b desktop: cashier workspace destinations (Active orders, Held, Hand over chips), New takeaway / Tables / Closed & refunds / Shift shortcuts, tick-to-combine bills, handover button (BIL-010/011/012, KIT-004 consumer)
- (next commit) this note

## Coded (untested)
- BIL-009 / BD-18: `RequiresPreparation` on menu item (default true) editable in Menu admin; ticket creation (`TicketFactory`) skips such lines; `ServeWhenNoKitchenWork` serves an order with no ticket so the bill can be requested. Quick Bill = Takeaway shortcut with no-prep items (no separate screen; mixed orders still raise KOT for prepared items).
- BIL-010: Android stays without cashier surface (BD-17). Nothing added to Android; the item is closed as "by decision" (flag for owner).
- BIL-011: destinations inside one workspace: chips Waiting / Invoiced / Partly paid / Paid (existing) + Active orders, Held, Hand over; buttons New takeaway, Tables (dine-in), Closed & refunds, Shift (Cashier only). Active order row opens the table (dine-in) or its bill (takeaway/delivery, bill requested first via the existing `TablelessOrders`); Held row resumes the draft in the order builder (`EditDraft`).
- KIT-004 consumer (left by Phase 8): "Hand over" chip lists Ready takeaway/delivery tickets; Hand over button prompts "Collected by (optional)" and calls the Phase 8 `HandoverAsync`; needs `kitchen.handover` (button hidden without it); an unpaid order is flagged "Payment pending" but may still be handed over (server rule unchanged).
- BIL-012: tick Waiting (Open, unpaid, not held elsewhere) bills, "Combine n bills" -> confirm -> `api/billing/combine` (first/oldest is the target); the combined bill opens afterwards.
- PAY-004: `ReceiptPrintReporter` listens to the print queue outcome of every Receipt job (auto-print, Print receipt, reprint from Closed Bills, retry) and posts Printed/Failed; the open bill refreshes and shows the banner with Reprint when the newest payment is Failed. Reprint prints only; never invoices or pays.
- CA4: Pay already sent the bill `RowVersion` and the server already answers 409 `CONCURRENCY_CONFLICT`; the desktop now says "Bill changed - review the new total, then confirm the payment again" and shows the refreshed bill. No server change.
- CA1-CA3: three-pane layout, payment column always visible: existing four-tier layout (400/420/340 down to 240/250/262) kept, see rulings.

## Schema changes NEEDING A MIGRATION (suggested name `Phase4x_CashierWorkspace`)
- `MenuItems.RequiresPreparation` boolean NOT NULL DEFAULT true.
- `Payments.ReceiptPrintStatus` integer NOT NULL DEFAULT 0 (0 NotRequested, 1 Printed, 2 Failed).
- No new table. No index. Backfill: none needed (defaults are the old behaviour). Optional SQL if a database was created before the defaults existed:
```sql
UPDATE "MenuItems" SET "RequiresPreparation" = TRUE WHERE "RequiresPreparation" IS NULL;
UPDATE "Payments"  SET "ReceiptPrintStatus" = 0 WHERE "ReceiptPrintStatus" IS NULL;
```

## API / contract changes (for doc 28)
- New: `GET api/cashier/workspace` (roles Admin, Manager, Cashier; read-only) -> `CashierWorkspaceDto { ServerTimeUtc, ActiveOrders, HeldOrders, CounterTickets }`, `CounterTicketDto { TicketId, TicketNumber, OrderId, OrderNumber, OrderType, CustomerName, CustomerPhone, ReadyAtUtc, IsPaid, ItemCount, ItemSummary }`. Caps 100 rows per list.
- New (earlier agent): `POST api/billing/combine` body `CombineBillsRequest { BillIds }` (2..6 ids, `billing.operate`, returns `BillDetailDto`); `POST api/billing/payments/{paymentId}/receipt-print` body `RecordReceiptPrintRequest { Status }` (`billing.operate`, returns `BillDetailDto`).
- Changed DTOs: `PaymentDto.ReceiptPrintStatus`; `MenuItem` DTOs and create/update requests carry `RequiresPreparation` (update: nullable, null keeps the stored value). Enum `ReceiptPrintStatus` (new, append-only).
- Desktop clients: `IBillingApi.RecordReceiptPrintAsync/CombineAsync`, new `ICashierWorkspaceApi.GetAsync`.
- `tests/HotelPOS.Api.Tests/authorization-matrix.txt`: 3 lines added (`api/billing/combine` AM--C, `api/billing/payments/{paymentId:int}/receipt-print` AM--C, `api/cashier/workspace` AM--C). Verify with `AuthorizationMatrixTests`.
- Rule changes: combine = Bills must all be `Open`, unpaid, one live bill per order, not held by another counter (manager may override a hold); it withdraws bills, consolidates orders, requests one new bill (existing commands) - no tax/payment rule touched.

## Business decisions used (38) - owner pending
- BD-10 invoice number issued at Finalize/Print bill (unchanged), BD-11 calendar-year reset (unchanged), BD-15 packaging charge taxed at item rate (unchanged): nothing in this phase changes them; they stay "DEFAULTED - confirm with CA".
- BD-17 no payments on Android: followed (no Android work). BD-18 Quick Bill only for no-prep items: followed.

## Rulings
- Ruling: the workspace keeps the existing adaptive pane tiers instead of a stacked layout below 1280 px - those tiers already keep all three panes and the payment column visible down to 1024 px and are covered by existing rendering tests - cost if wrong: owner wanting a literal stacked layout needs a follow-up in `CashierWorkspaceView.xaml.cs`.
- Ruling: the extra destinations are chips plus shortcut buttons inside the workspace, not new sidebar items, and the old "Closed Bills" / "Takeaway" / "Cashier home" modules stay in the sidebar - keeps old routes working, avoids a nav rewrite that Phase 10/11 also touch - cost: duplicate entry points remain until the owner picks.
- Ruling: Held shows every held draft (any waiter or counter), not only the cashier's own - the counter resumes a customer's order whoever started it; cost: a waiter's draft could be resumed by a cashier (resuming does not send it).
- Ruling: Hand over of an unpaid order is allowed with a "Payment pending" badge and a warning in the prompt - Phase 8 handover command has no payment rule and payment rules belong to Phase 10 - cost: food can leave unpaid until Phase 10 decides.
- Ruling: receipt print status "Printed" means the print queue delivered the job to the printer driver or network socket, not that paper came out; "Failed" is set after the queue's retries are exhausted - there is no printer feedback channel - cost: a jammed printer still shows Printed.
- Ruling: no receipt status is recorded when no printer is configured or auto-print is off (stays NotRequested, no banner) - enum meaning in the contract - cost: a terminal without a printer shows no banner.
- Ruling: `ReceiptPrintReporter` is started through an optional constructor argument of `DocumentPrinter` (singleton chain) rather than ShellViewModel - avoids editing the shell constructor that other phases change - cost: if `DocumentPrinter` is replaced in DI the reporter stops listening.
- Ruling: Quick Bill is the Takeaway shortcut with no-prep items, not a separate screen or order type - BD-18 asks only for KOT skipping - cost: no one-tap "pay now" shortcut yet.

## Existing tests likely to break
- Desktop: `CashierWorkspaceViewModelTests` (chip list now has 8 chips, `QueueFilter` enum extended, `Rebuild` for new filters, the optional services `ICashierWorkspaceApi`/`IDialogService` are resolved from the provider); `ScreenRenderingTests` for `CashierWorkspaceView.xaml` and the `Cashier.xaml` templates (new bindings `ReceiptNotPrinted`, `CanMark`, `IsMarked`, `Rows`); any test asserting the old text "This bill was changed on another counter" (now "Bill changed - review the new total ..."); `BillingViewModelTests` constructing `BillDetailViewModel` (new optional last argument, compiles unchanged); tests constructing `DocumentPrinter` positionally (new optional last argument).
- Api: `AuthorizationMatrixTests` (3 lines added by hand), seed/menu tests that compare the full `MenuItemDto`/create request shape, `OrderFlow` tests that create orders of items with no kitchen need.
- Application: tests of `CreateOrder` / `CreateSupplementalOrder` / `TicketFactory` that count tickets (a no-kitchen line makes none); bill DTO snapshot tests (`PaymentDto.ReceiptPrintStatus`).
- Client / bUnit: none expected.

## Gaps
- No tests written or run; no screenshot or device check of the workspace, the banner or the combine flow.
- Not coded: a dedicated Quick Bill screen, server-side hold of a bill/order from the cashier (held = existing Draft orders only), a Refunds list tab (Closed & refunds opens the existing Closed Bills screen), a Shift tab inside the workspace (shortcut to Cashier home), the stacked layout below 1280 px, per-item "no kitchen" badge in the order builder menu tiles, a cashier-side notification entry for Ready counter food (the Phase 8 uncollected event only refreshes the list).
- Realtime: `api/cashier/workspace` lists refresh on payment/bill/handover/uncollected events and every 60 s; order and ticket events are not subscribed (the cashier role does not receive them).
- Android: no cashier read-only queue (BD-17); BIL-010 to be closed "by decision" unless the owner changes BD-17.
- Combine does not combine bills of split orders (server refuses with a message) and takes back the bills before merging; a failure after the withdraw leaves the bills withdrawn (the message says so).

## Possible merge conflicts with Phase 10 (and 8/11)
- `Desktop/Modules/Billing/BillDetailViewModel.cs` (constructor gains the last optional `receipts` argument, `OnBillChanged` first line, `Dispose`, `OnNavigatedToAsync`, two conflict-message strings, new `ReceiptNotPrinted` block after `IsPaid`).
- `Desktop/Themes/Cashier.xaml` (banner before `<!-- Form -->` in the payment template; checkbox in `Cashier.BillCard`).
- `Desktop/Modules/Billing/CashierWorkspaceViewModel.cs` (enum, chip list, `Filter` attribute, `IsEmpty`, `EmptyTitle/EmptyMessage`, `RefreshAsync`, `Rebuild`, subscriptions) and `CashierWorkspaceView.xaml`; new partial file `CashierWorkspaceViewModel.Destinations.cs`.
- `Desktop/Modules/Billing/BillingQueueViewModel.cs` (`CanMark`, `IsMarked` in `BillQueueItemViewModel`).
- `Desktop/Startup/AppHost.cs` (two `AddSingleton` lines), `Desktop/Services/Printing/DocumentPrinter.cs` (constructor), `Desktop/Services/Api/BillingApi.cs` (already extended by 402d06e/bae8563).
- `Application/Features/Billing/BillSteps.cs` (one line `ReceiptPrintStatus` in the payment projection), `Contracts/Billing/BillingContracts.cs` (`PaymentDto.ReceiptPrintStatus`), `Domain/Billing/Bill.cs` (`Payment.ReceiptPrintStatus` + `RecordReceiptPrint`), `BillingConfigurations.cs` (one default): if Phase 10 adds Payment/Refund fields or `CashShiftId` rules there, merge by hand; the migration must include both.
- `tests/HotelPOS.Api.Tests/authorization-matrix.txt` (keep sorted; `api/billing/...` lines).
- Not touched: GST/tax calculation, payment/refund/void rules, cash-shift logic.
