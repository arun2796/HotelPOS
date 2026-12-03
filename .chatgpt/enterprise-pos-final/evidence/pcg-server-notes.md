# Code-completion wave: SERVER BUSINESS (Phases 8, 9, 10, 11 gaps) - code only, untested

Branch `feature/c-server` (worktree `HotelPOS-c-server`, from e865c0a). No test written or run, no database touched, migration never applied. Whole solution builds with 0 errors (WPF BG1002 glitch: delete `src/HotelPOS.Desktop/obj/Debug` and rebuild). `dotnet ef migrations has-pending-model-changes` reports no changes after the migration.

## Commits (oldest first)
- 6c3d281 billing: payment verification (PAY-003), payment plan (BIL-004), item discount approver, GSTR-1 seller snapshot, day-end no-shift exceptions (BD-30)
- 7529bf5 billing: combine supports split orders and is one transaction; cashier hears kitchen ticket updates
- 57f8148 menu: import publishes StockChanged, stock overview lists switched-off dishes, Category.ParentId, export parent category and image file, weight-based portion stock units
- ef48b8e kitchen: per-station uncollected reminder, ticket DTO carries pickup/collected-by/recalls/amendment history, manager kitchen monitoring query
- (next) migration `Phase49_CodeGaps` + this note

## Gaps closed - now "Coded (untested)"
Phase 10
- PAY-003: `Payment.VerificationStatus` (NotRequired/Pending/Verified/Failed) + `ExternalTxnId`; a payment on a `Gateway` method is recorded Pending, is NOT counted in `PaidAmount`, shifts or reports until `POST api/billing/{id}/payments/{paymentId}/verify` confirms it (verified-only rule). Rejecting it, settling, voiding or reopening the bill fails the other pending rows.
- BIL-004 (server side): `GET api/billing/{id}/payment-plan?mode=Equal&parts=3` / `mode=ByAmount&amounts=100,50.5` returns the shares (equal: extra paise to the first shares), what remains and whether the plan covers the balance. Read-only; each share is then paid through the normal payment endpoint.
- Item discount approval column: `BillItem.ItemDiscountApprovedBy` (manager who approved a line discount above the cap), in `BillItemDto`.
- GSTR-1 uses `Bill.SellerSnapshotJson`: the frozen seller state decides intra/inter-state and the default place of supply; new warning `SELLER_GSTIN_CHANGED` when the invoice GSTIN differs from the filing GSTIN. The return header GSTIN stays the live setting (ruling).
- Day-end exceptions for no-shift payments (BD-30): `DayEndSummaryDto.Exceptions` (`DayEndExceptionRowDto`): payments, refunds and reversals with no shift id after `Cash.AttributionCutoverUtc`, with the approving manager read from the audit row.
- Day-end and P&L read `CashAdjustments`: already done by Phase 18 (RPT-008, `p18-notes.md`); nothing to add.
Phase 9
- Combine of split orders (BIL-012): every live bill of the chosen orders comes along (all must be Open, unpaid, not held by another counter); the split is undone and one bill covers the merged order. Needs bills of at least two different orders.
- Combine failure after the withdraw: the command is one transaction (the inner commands join it, `TransactionBehavior`), so a later failure already rolled everything back. The "bills stay withdrawn" error hints were wrong and now say "Nothing was changed."
- Cashier realtime: ticket updates (`KitchenTicketUpdated`) now reach holders of `billing.operate`; order events already did (`OrderEvents.Watchers`), so the 60 s poll can go once the Desktop subscribes.
Phase 11
- Import publishes `StockChanged` for the dishes whose count/switch it touched (apply and undo) next to `MenuChanged`.
- `GetStockOverview` also lists active dishes that are switched off without a count.
- Subcategory: `Category.ParentId` (one level), `CategoryDto.ParentId/ParentName`, `MenuCategoryDto.ParentId`, create/update category accept `ParentId` (update: null keeps, 0 = top level). Export adds two columns after the import columns: `Parent category` and `Image file` (file name only).
- Weight-based portion stock (BD-19): `MenuItemPortion.StockUnitsPerPortion` is editable (`SaveMenuItemPortionRequest`, `MenuItemPortionDto`) and `OrderStock` takes/returns `ceil(sum(quantity x units))` per dish per request.
Phase 8
- Pickup kind and amendment history in DTOs: `KitchenTicketDto` now carries `CompletedByName`, `CollectedBy`, `RecallCount`, `LastRecallReason`, `Amendments` (list of `KitchenAmendmentDto`) next to `PickupKind` and `AmendmentCount`; Completed lists and ticket detail use the same mapping.
- Uncollected reminder per station: `PreparationStation.PickupReminderMinutes` (null = setting, 0 = off); `NotifyUncollectedTickets` applies it per ticket. Admin: `SaveStationRequest/StationDto.PickupReminderMinutes` (update: null keeps, negative clears).
- Manager kitchen monitoring: `GET api/kitchen/monitoring` (`reports.view`) - per station New/Accepted/Preparing/Ready, Delayed, Uncollected, oldest Ready wait, today's completed/handed over/recalled/amendment slips/average prep, plus the uncollected list.

## Gaps not reached / skipped
- Phase 9 server-side hold of a bill/order from the cashier: not built. Held = Draft orders (already saved by any role through `POST api/orders`); a real "park a requested bill" state needs a state-machine decision (owner/doc 07), not just code.
- Owner decisions untouched: BD-10/11/12/14/15, BD-17 (BIL-010).
- Android approval sheet, PRN-003/004/006, RT-008 hub `stationId`, KOT reprint reason: other agents or UI.
- No gateway exists: nothing calls the verify endpoint except a cashier/manager by hand; no webhook.
- Payment-plan shares are not remembered on the server (each client keeps its own plan UI state).
- `ItemDiscountApprovedBy` is not back-filled for old lines (the audit row still names the approver).
- Export of `Parent category`/`Image file` is not read back by the importer; import of subcategories and images is not built.

## Schema / migration summary - `20261203100652_Phase49_CodeGaps`
- `Payments.VerificationStatus` int NOT NULL DEFAULT 0 (existing rows = NotRequired), `Payments.ExternalTxnId` varchar(100) NULL.
- `BillItems.ItemDiscountApprovedBy` int NULL.
- `Categories.ParentId` int NULL, self FK (Restrict), index `IX_Categories_ParentId`.
- `PreparationStations.PickupReminderMinutes` int NULL.
- No backfill SQL needed: every new column is NULL or has the right default for old rows. Never run `database update` from this branch before Phase 21.

## API / contract changes (for 28)
All additive; old clients keep working.
- New routes: `POST api/billing/{id}/payments/{paymentId}/verify` (`VerifyPaymentRequest {Verified, ExternalTxnId, RowVersion}`, `billing.operate`, returns `BillDetailDto`); `GET api/billing/{id}/payment-plan` (`PaymentPlanDto`, `billing.operate`); `GET api/kitchen/monitoring` (`KitchenMonitoringDto`, `reports.view`). Matrix lines added.
- New enum `PaymentVerificationStatus` (append-only); `PaymentPlanMode`.
- `PaymentDto` + `VerificationStatus, ExternalTxnId, CanVerify`; `BillItemDto` + `ItemDiscountApprovedBy`; `DayEndSummaryDto` + `Exceptions`; `GstIssueCodes.SellerGstinChanged`; audit action `Payment.Verified`; bill change type `PaymentVerified`.
- `CategoryDto` + `ParentId, ParentName`; `CreateCategoryRequest/UpdateCategoryRequest` + `ParentId`; `MenuCategoryDto` + optional `ParentId`; `MenuItemPortionDto` + `StockUnitsPerPortion`; `SaveMenuItemPortionRequest` + `StockUnitsPerPortion` (null keeps); `StationDto/SaveStationRequest` + `PickupReminderMinutes`.
- `KitchenTicketDto` + `CompletedByName, CollectedBy, RecallCount, LastRecallReason, Amendments`.
- Behaviour: Gateway-method payments wait as Pending (Status stays `Voided`, so every "all payments except Voided" total skips them); combine accepts split orders and says "Nothing was changed." on failure; `KitchenTicketUpdated` also goes to `billing.operate`; menu export CSV has two extra trailing columns; import apply/undo also send `StockChanged`.

## Rulings
- Ruling: a Pending gateway payment is stored with `Status = Voided` and `VerificationStatus = Pending` - why: every money total already skips `Voided`, so unverified money can never leak into a report; no query had to change - cost if wrong: a screen that shows `Status` alone calls it "Voided"; clients must read `VerificationStatus` (the DTO has it and `CanVerify`).
- Ruling: verification changes no shift or day; the row keeps the shift/time it was recorded with - why: the money was taken then - cost: a payment verified after the shift closed counts in the closed shift's Z snapshot only through live recount for open reports.
- Ruling: the verify endpoint needs `billing.operate`, no manager approval - why: no gateway ships; the cashier is the only verifier today - cost: a stricter rule needs an approval action.
- Ruling: payment plan is a read-only calculation, nothing saved - why: the bill's own balance/settle rules must stay the only authority - cost: two terminals can show different plans for the same bill.
- Ruling: GSTR-1 header GSTIN stays live while per-invoice state uses the snapshot - why: a return is filed under one registration - cost: a mid-period GSTIN change shows only as a warning.
- Ruling: combine undoes the split of a split order - why: the guests asked for one bill - cost: a split bill that was meant to stay split cannot be combined with another table in part.
- Ruling: weight-based stock rounds up per dish per request - why: the count is a whole number and must never oversell - cost: many separate half-portion orders consume 1 count each (over-consume), a cancel returns `ceil` too, so the count can drift by up to 1 per request; use whole-portion counting where that matters.
- Ruling: `Category.ParentId` is one level deep and export keeps `Category` as the dish's own category - why: a re-import of the exported file stays a no-op - cost: no deeper trees.
- Ruling: monitoring uses `reports.view` (managers and admin), not a new permission - why: adding a permission needs the role matrix migration and an owner decision - cost: a custom role needs `reports.view` for the board.
- Ruling: per-station reminder override uses `0` = off and null = the global setting; a negative value in a save request clears - why: old clients omit the field and must not wipe it - cost: awkward sentinel values.

## Existing tests expected to break
- Application: `BillingTests` that count `Payments` with `Status` of a Gateway method (none exist today); tests that construct `PortionSpec`/`StationDto`/`MenuCategoryDto` positionally (new trailing optional members, still compile); `DayEndTests`/`GstTests` that compare full DTOs (new `Exceptions` list, new warnings); combine tests expecting refusal for split orders or "bills stay withdrawn" text.
- Api: authorization matrix gets three lines (verify, payment-plan, kitchen/monitoring); JSON snapshot tests of `PaymentDto`, `BillItemDto`, `CategoryDto`, `MenuItemPortionDto`, `KitchenTicketDto`, `StationDto`; model/migration tests until the migration is applied (`has-pending-model-changes` is clean).
- Stock: `OrderStock` tests with portions whose `StockUnitsPerPortion` != 1 (default 1 keeps old behaviour); `GetStockOverview` row counts when a dish is switched off without a count.
- Menu export tests that compare the CSV header row (two extra trailing columns).

## Merge hot spots
- `Contracts/Billing/BillingContracts.cs`, `Contracts/Menu/MenuContracts.cs`, `Contracts/Kitchen/KitchenContracts.cs`, `Contracts/Cash/CashContracts.cs` (appended members next to other agents' additions).
- `Api/Controllers/BillingControllers.cs` (two endpoints and a `using`), `tests/HotelPOS.Api.Tests/authorization-matrix.txt` (three lines), `Domain/Billing/Bill.cs` (Payment/BillItem members, `Settle`, `CancelUnpaid`, `RefundableAmount`), `Application/Features/Kitchen/KitchenTickets.cs` (ToDto signature), `KitchenSync.cs` (`KitchenAudiences.Monitoring` - if c-secperf reworks audiences keep `Permissions.BillingOperate`), `OrderStock.cs` (`Quantities` is now `QuantitiesAsync`), `DayEndChecks.cs`, `GstData.cs`, `ImportExecutor.cs`.
- Migrations: `Phase49_CodeGaps` is the only new one this wave; `AppDbContextModelSnapshot.cs` will conflict with any other migration - regenerate rather than hand-merge.
