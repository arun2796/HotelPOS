# 10 Business Flow Verification (Phases 7 and 8)

Every row names a test that exists and passed in this session's runs (Debug, local PostgreSQL). "Owner decision" = behaviour the repository documents as chosen by the owner; it is tested, not changed. Nothing here is UAT- or production-verified, and no physical device, printer or second terminal took part.

## Phase 7 — workflow verification (master prompt §5, §6, §7)

### §5 Menu and portions
| Requirement | Evidence (test) | Status |
|---|---|---|
| Configurable portions with independent price | `PortionOrderTests` (73 portion tests across Domain/Application/Api), e.g. `AParcelOfAPortion_AddsPackingOncePerUnit_AndShowsBothInTheDisplayName` | AUTOMATED TEST VERIFIED |
| Historical price/name frozen after sale | `PriceEditAfterSend_DoesNotChangeTheSentLine`, `APriceEditAfterBilling_ChangesNeitherTheBillNorTheInvoice`, `Create_SnapshotsPriceAndTax_SoLaterMenuChangesDoNotAlterTheOrder`, `DeletingAPortion_NullsTheOrderItemPortionId_AndKeepsTheFrozenName` | AUTOMATED TEST VERIFIED |
| Parcel/packing charges | `AParcelOfAPortion_…`, `Parcel_AddsPackagingChargeToThePriceAndMarksTheName` (Api) | AUTOMATED TEST VERIFIED |
| Excel import compatibility | `MenuTemplateWorkbook_ImportsMultiPortionDishes_Packing_Stock_AndUndoRemovesAll`, `PortionAndStockImport_ValidatesErrors_AndReImportUndoRestoresPreviousPortions` | AUTOMATED TEST VERIFIED (docs/ops/12 still says the import has no portions column — documentation is stale, not re-reconciled here) |
| **Quantity conversion / inventory unit** | The system has **no inventory-unit conversion**: a portion's quantity/unit ("500 GM", "1 KG") is a label. **Owner decision** (`docs/superpowers/specs/2026-11-25-portion-pricing-design.md`): every portion sold takes **1** off the item's count, whatever its size. Tested by `Stock_TakesOnePerQuantity_ForAnyPortion`. | Rule TESTED; a true per-gram/per-unit inventory is **not implemented** — a business decision (see "Needs decision") |

### §6 Tables and chairs
| Requirement | Evidence | Status |
|---|---|---|
| Independent customer groups at one table; overlapping chair use refused | `Acceptance_ChairPartyFlow_SignalRSync_Conflict_OccupiedLock_AndSelectiveRelease`, `Builder_WhenAllChairsOccupied_BlocksNewPartyOrderWithMessage` (Client) | AUTOMATED TEST VERIFIED |
| One group pays, the others keep their orders | `SimultaneousLock_And_PayReleasesOnlyThatBillChairsAndLetter_WithBillMetadataAndTotalsPreserved`, `BillLetter_LockChairs_LeavesRemainingLettersAndChairsAvailable_And_IndependentAcrossTables`, `SplitBySeat_GivesEveryPartItsOwnInvoice_AndFreesTheTableOnlyWhenTheLastPartIsPaid` | AUTOMATED TEST VERIFIED |
| Reservations, overlap refused, no-show, auto-release, waiting list | `CreateReservation_WhenOverlapExists_FailsWithDuplicate`, `MarkNoShowReservation_SetsStatusNoShow`, `Acceptance_OrderEditLock_Waitlist_AutoRelease_AndFloorReport` | AUTOMATED TEST VERIFIED (waiting list has **one** acceptance test only — thin) |
| Join / unjoin / merge tables | `Acceptance_JoinAndUnjoinTables_BlocksUnjoinWhileOrderOpen`, `Merge_LocksTheCompanion_BillsOnOnePrimaryOrder_AndFreesBothWhenThePartyLeaves`, `MergeRules_RefuseRepeatedAndInvalidMemberships_AndKeepTheTables` | AUTOMATED TEST VERIFIED |
| Order transfer | `MyTables_IsolatesByAuthenticatedWaiter_UpdatesOnTransfer_AndDisappearsOnSettle` | AUTOMATED TEST VERIFIED (only one transfer test) |
| Split bills (by chair, equal share, seat group) | `Acceptance_SplitOrder_ByChairAndEqualShare_PreservesExactTotal`, `SplitPayment_SettlesAtTheTotal_ClosesTheOrder_AndReleasesTheTable`, `Reopen_UndoesTheWholeSplit_…` | AUTOMATED TEST VERIFIED |

### §7 Live stock
| Requirement | Evidence | Status |
|---|---|---|
| Server-controlled count, deducted once when submitted to the kitchen; drafts take none | **new** `StockRulesTests.ADraftOrder_TakesNoStock_UntilItIsSubmittedToTheKitchen_AndThenTakesItExactlyOnce` | AUTOMATED TEST VERIFIED |
| Append deducts only the new quantity | **new** `AppendingItems_TakesStockOnlyForTheNewQuantity` | AUTOMATED TEST VERIFIED |
| Approximate mode: never refuses, stops at zero, then sells out | **new** `ApproximateStock_NeverRefusesAnOrder_StopsAtZero_AndThenSwitchesTheItemOff` | AUTOMATED TEST VERIFIED |
| Tracking off: no count, no ledger | **new** `AnItemWithoutStockTracking_NeverChangesACount_NorWritesALedgerRow` | AUTOMATED TEST VERIFIED |
| Cancel restores only the cancelled line; full cancel restores all | **new** `CancellingOneLine_PutsBackOnlyThatLinesQuantity`, existing `ExactStock_CountsDownOnProcess_RefusesTooMany_SellsOutAndComesBackOnCancel` | AUTOMATED TEST VERIFIED |
| Kitchen refill brings a sold-out dish back; set/disable tracking | **new** `ARefill_BringsASoldOutItemBackOnSale_AndTurningTrackingOffNeedsTheAvailabilitySwitch` | AUTOMATED TEST VERIFIED. **Behaviour to know:** turning tracking *off* on a sold-out dish does not re-open it; the kitchen uses the availability switch (documented, left unchanged) |
| Void/refund: restock vs waste, ledger | `StockLedger_RecordsEveryMovement_AndWasteNeedsAReason` | AUTOMATED TEST VERIFIED |
| Stock changes reach all terminals | `StockAcceptanceApiTests.TheClientsScenario_IdliBiryaniGrill_AllFiveRolesSeeTheSameCounts_AtEveryStep` (SignalR) | AUTOMATED TEST VERIFIED |
| Concurrent overselling | `TwoCaptainsOrderingTheLastPortionAtOnce_OneGetsItAndTheOtherIsTold` and **new** `FourteenCaptainsRacingForNinePortions_NeverOversell_AndTheLedgerMatches` (14 parallel orders, seeded quantities; accepted + left = 9; ledger = accepted; refusals are 4xx; 5 consecutive passes) | AUTOMATED TEST VERIFIED |

## Phase 8 — financial and concurrency accuracy (§9)
| Requirement | Evidence | Status |
|---|---|---|
| GST, discount sharing, rounding, round-off on/off | existing `BillCalculatorTests` (12) **plus new** `BillCalculatorInvariantTests`: 5 000 seeded random bills (1–8 lines, 0/5/12/18/28 % GST, modifiers, parcel packing, cancelled lines, percentage and fixed discounts, round-off on/off): shares add up to the discount, tax groups add up, `Σ line totals = taxable + tax`, grand = taxable + tax + round-off, round-off ≤ 0.50 and whole-rupee, every amount at 2 decimals, never negative | AUTOMATED TEST VERIFIED |
| Packing never double-counted | **new** `TheLineAmount_IsQuantityTimesUnitPricePlusModifiers_AndThePackingChargeIsNeverAddedTwice` (2 000 random lines). *Finding:* the calculator expects the order to have folded packing into the unit price; `BillLineInput.PackagingCharge` is informational | AUTOMATED TEST VERIFIED |
| Cash / UPI / Card / mixed payments, refunds, change | `SplitPayment_SettlesExactlyAtTheTotal`, `CashAboveTheBalance_SettlesAndHandsBackChange`, `NonCashOverpayment_IsRejected`, `Refund_CannotExceedWhatIsLeftOfThePayment`, `RefundingEverything_MarksThePaymentsAndTheBillRefunded`, `ASplitDiscountedOrder_PaidInPartsAndThreeWays_AndRefunded_ReconcilesToTheDayEndFigures` | AUTOMATED TEST VERIFIED |
| Shift reconciliation / day end | `ShiftReconciliationApiTests`, `FullBusinessDayScenarioTests.ScenarioH…` (needs `pg_dump`/`pg_restore` on the PC; skips the Day-End leg otherwise) | AUTOMATED TEST VERIFIED on this PC |
| No duplicate invoices/payments on retry | `Payment.IdempotencyKey` unique index + `TwoPaymentsAtOnce_OneWins_TheOtherGetsAConflict`, `ScenarioE_ConcurrentBillRequests_AndHostRestart_NeverCreateDuplicateBills_AndRecoverOriginal`, `IdempotencyStore_*` (analysis: `11_SECURITY_REMEDIATION.md` SEC-4) | AUTOMATED TEST VERIFIED |
| Offline: safe drafts, no false acceptance | `Draft_RoundTrips_PerTable_AndKeepsThePendingKey`, `OfflineBanner_*`, `Builder_WhenLockedByAnotherWaiter_ShowsLockBannerAndBlocksWrites`, `IdempotentSenderTests`; reconnect resync (Phase 3) | AUTOMATED TEST VERIFIED (no real Wi-Fi drop on a device) |

## Needs decision (owner)
1. **Inventory unit conversion** — keep "1 portion sold = 1 count" or introduce a per-item inventory unit (e.g. grams) with a conversion factor per portion. Large change (domain, import, UI, reports); not started.
2. Turning stock tracking off on a sold-out dish: keep "stays unavailable until the kitchen flips availability" (current) or re-open automatically.
3. `docs/ops/12-portions-release.md` says the import has no portions column but a test imports multi-portion workbooks — which is right?

## Thin spots (honest list)
Waiting list (1 test), order transfer (1 test), real multi-terminal behaviour (all concurrency is in one process on one PostgreSQL), long-running soak, physical thermal printing, bank/UPI gateway behaviour (not integrated).
