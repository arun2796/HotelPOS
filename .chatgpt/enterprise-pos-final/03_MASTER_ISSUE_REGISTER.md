# 03 Master Issue Register (reconciled 2026-12-04)

Source audits (2026-12-02, read-only, `main` @ 6e770eb): 09 floor, 11 orders/drafts, 14 kitchen/print, 16 billing, 17 shift/reports, 18 stock,
21 desktop shell, 22 Android, 05 roles, 26 realtime/security. Each ID's full entry (file:line, reproduction, root cause, fix) is in the source doc.

**Reconciliation basis.** Every row below was re-judged on 2026-12-04 against the code on `feature/final-production-gap-closure` @ 221e23b and the test evidence in
`evidence/` (Phase 19 notes `p19-*-notes.md`, Phase 20 `p20-regression-summary.txt`, gap-closure notes `fpg-*-notes.md`, gate `fpg-gate-progress.txt`:
build 0 errors; Domain 813, Application 633, Api 338, Client 485, Desktop 716 (+2 skipped), 0 failed). The old labels ("Fixed", "Coded (untested)", "Part-coded",
"Open") are gone. A status is one of the seven values below, nothing else.

| Status | Meaning |
|---|---|
| IMPLEMENTED AND VERIFIED | code exists AND an automated test (named in the evidence column, or in the cited evidence file) exercises the behaviour and passed in the gate run. Automated means a unit/integration/bUnit/WPF-render test; it is **not** a device, printer or UAT check |
| IMPLEMENTED BUT NOT VERIFIED | code exists; no automated test pins the behaviour (a manual emulator spot-check or screenshot may be cited, but it is not a test) |
| PARTIALLY IMPLEMENTED | a stated part is built, a stated part is not |
| NOT IMPLEMENTED | nothing built |
| BLOCKED | cannot proceed without something outside the code (an owner artefact) |
| OWNER DECISION REQUIRED | code (if any) is done; the closure needs an owner or accountant decision or action |
| NOT APPLICABLE | the defect no longer exists in this scope |

**Pending, not yet merged into these statuses** (clearly marked, do not read as results): wave 2 code fixes (waiter table cards for paid orders with outstanding food;
waitlist promote buttons), Windows UI verification, Android UI verification, release builds, CI result (the performance and soak re-run is done, 25 section 8). See "Pending placeholders" at the end.

## Counts (150 rows)

| Status | Rows |
|---|---|
| IMPLEMENTED AND VERIFIED | 111 |
| IMPLEMENTED BUT NOT VERIFIED | 28 |
| PARTIALLY IMPLEMENTED | 7 |
| NOT IMPLEMENTED | 0 |
| BLOCKED | 1 |
| OWNER DECISION REQUIRED | 3 |
| NOT APPLICABLE | 0 |
| **Total** | **150** |

Severity: **P0** money/data corruption or wrong customer, **P1** core workflow broken or auth bypass, **P2** degraded or edge, **P3** polish. Totals by severity: P0 7, P1 38, P2 67, P3 38.
Some rows restate another ID ("->" or "(= ...)"); the P0s collapse to 6 distinct defects. Phase column = plan in 30. "Verified" never means hardware, device, printer, UAT or production.

Evidence shorthand: `p19-app`/`p19-api`/`p19-client`/`p19-desktop`/`p19-domain` = `evidence/p19-*-notes.md`; `fpg-floor|kitchen|billing|security|migration` = `evidence/fpg-*-notes.md`;
`33 P4` = test report 33, section of that phase; `p21-android` = `evidence/p21-android-notes.md`; `34` = UX test matrix status.

| ID | Sev | Title | Phase | Status | Evidence |
|---|---|---|---|---|---|
| FLR-001 | P0 | Multi-group table opens group A's order as "the table's order" | 2B | IMPLEMENTED AND VERIFIED | Client `Details_TableWithTwoGroups_...`; Desktop `TableGroupsViewModelTests` (33 2B) |
| ORD-001 | P0 | Append retried after a later append runs twice (single LastAppendKey) | 2B | IMPLEMENTED AND VERIFIED | Application `AppendRetriedAfterALaterAppendCommitted_...`; fpg-kitchen `AdditionalOrderingRecoveryTests` (10) |
| DRF-002 | P0 | Another builder on the same slot destroys an uncertain send's draft + key | 2B | IMPLEMENTED AND VERIFIED | Client `Builder_OnASlotHoldingAnotherUnconfirmedSend_...`; Desktop `UncertainSend_IsNotErasedByOpeningAnotherBuilderOnTheSameSlot` |
| KIT-001 | P0 | Merge orders cancels in-flight tickets while items stay billable (= FLR-007, ORD-005) | 2B | IMPLEMENTED AND VERIFIED | Application `MergeOrdersTests` x4, `ConsolidationTests` |
| BIL-001 | P0 | Settling a bill force-completes unprepared tickets (= KIT-002); reworked by BD-04b (payment never confirms collection) | 2B | IMPLEMENTED AND VERIFIED | `SettleKitchenMatrixTests` (12), `SettleKitchenTests`; Api `KitchenSettlementApiTests` (2) |
| SHF-001 | P0 | Fully refunded payment drops out while its refund still subtracts (= RPT-001) | 2B | IMPLEMENTED AND VERIFIED | `ExpectedCash_AfterAFullCashRefund_StillMatchesTheDrawer` |
| RPT-001 | P0 | Payments report/day-end wrong after a full refund -> SHF-001 | 2B | IMPLEMENTED AND VERIFIED | `PaymentsReport_AfterAFullRefund_ShowsTheSaleTheRefundAndZeroNet` |
| RT-001 | P1 | Android lost-response send duplicated after reopening the builder | 2B | IMPLEMENTED AND VERIFIED | Client `Builder_RestoredAfterALostReply_...` |
| ORD-002 | P1 | Android keeps key after 409; server replays stored 409 forever | 2B | IMPLEMENTED AND VERIFIED | Client `Builder_AConflictOnSend_...`; Api state-dependent 409 not replayed (33 2B) |
| ORD-004 | P1 | Merge accepts Draft orders -> double deduction / unbilled KOT (= STK-003) | 2B | IMPLEMENTED AND VERIFIED | `MergeOrdersTests` |
| ORD-005 | P1 | Merge cancels source tickets, rewrites batch numbers -> KIT-001 | 2B | IMPLEMENTED AND VERIFIED | `MergeOrdersTests`, `ConsolidationTests` |
| STK-003 | P1 | Merge into held draft then submit deducts twice -> ORD-004 | 2B | IMPLEMENTED AND VERIFIED | `MergeOrdersTests` |
| KIT-002 | P1 | -> BIL-001 | 2B | IMPLEMENTED AND VERIFIED | as BIL-001 |
| FLR-007 | P1 | MergeOrders destroys kitchen state, no preview | 2B/5 | IMPLEMENTED AND VERIFIED | `ConsolidationTests` (preview, original order and KOT kept, no second stock call); Api `ConsolidationApiTests` |
| KIT-004 | P1 | No real Picked/handover model; Completed conflates pickup, bulk serve, settle | 3 | IMPLEMENTED AND VERIFIED | Domain `Complete_RecordsWaiterPickup`, `HandOver_RecordsCounterHandover_OnlyFromReady`; Application `KitchenFlowTests` (counter handover), `SettleKitchenMatrixTests`; Desktop `CompletedOrdersTests` (pickup wording) |
| KIT-009 | P3 | Legacy intermediate state/buttons; pickup button shown to rejected roles | 3 | IMPLEMENTED AND VERIFIED | Client `KitchenBoard_...`, `Details_ConfirmPickup_IsOfferedOnlyToWaitersAndManagers`; Desktop `KitchenBoard_HasNoStartButton_AndShowsAcceptedInPreparing` |
| FLR-013 | P2 | Table status + guest count driven by one pointer order | 3 | IMPLEMENTED AND VERIFIED | Domain `TableOccupancyTests` (16), Application `Floor.TableOccupancyTests` (6) |
| FLR-002 | P1 | Occupancy without chair allocation (desktop Occupy, reservation seat); BD-30: keypad Occupy is now an adapter over SeatParty | 4 | IMPLEMENTED AND VERIFIED | fpg-floor `ChairedSeatingPathTests` (14: `NoSeatingPath_CanSeatAChairedTableWithoutChairs` x5); Api `FloorSeatingApiTests`. Residual UI nit: Desktop ShowRelease still keys on `Occupied && no order` for a keypad-seated table (not a data defect) |
| FLR-003 | P1 | MoveOrder within same table orphans a chair | 4 | IMPLEMENTED AND VERIFIED | `ChairChangeTests.MoveOrder_OnTheSameTable_IsRefused_NoChairIsOrphaned` |
| FLR-004 | P1 | Payment = departure; no paid-still-seated, no cleaning (BD-29: only explicit Departed frees chairs) | 4 | IMPLEMENTED AND VERIFIED | `ChairLifecycleTests` (`PayingGroupA_LeavesBAndCUntouched...`, `PaidSeatedGroup_IsNeverAutoDeparted_ByAnyTimer`); `ChairScenarioTests.PaidCustomers_RemainSeated...` |
| FLR-008 | P1 | Move/Merge/Split bypass ownership, edit lock, row version | 4 | IMPLEMENTED AND VERIFIED | `ChairChangeTests.AnotherWaiter_CannotChangeOrMoveMyGroup_ManagerCan`, `MoveWithStaleRowVersion_Conflicts` |
| FLR-010 | P2 | Seating two groups on one table at once -> false conflict | 4 | IMPLEMENTED AND VERIFIED | `SeatingConcurrencyTests.TwoWaitersDifferentChairsSameTableConcurrently_BothSucceed` |
| FLR-011 | P2 | No command to release/change individual chairs | 4 | IMPLEMENTED AND VERIFIED | `ChairChangeTests.CustomerLeavesEarly_...`; Client `WaiterScreensTests.ChairGroups`; Desktop `ChairGroupsTests` |
| FLR-012 | P2 | Abandoned drafts hold chairs and bill letters forever | 4 | IMPLEMENTED AND VERIFIED | `DraftHoldTests` (7) |
| FLR-017 | P2 | Server lets a new group take Reserved/Cleaning chairs | 4 | IMPLEMENTED AND VERIFIED | `ChairAllocationTests.ReservedChair_OnlyTheReservationCanTakeIt` |
| FLR-018 | P2 | Reservation integrity: chair holds, seating, capacity, overlap race (BD-31: one table per booking) | 4 | PARTIALLY IMPLEMENTED | Built and tested: exclusion constraint, capacity, named clash, hold job (`ReservationIntegrityTests`, `ReservationHoldJobTests`). NOT built: multi-table bookings (no approved scope) |
| FLR-019 | P2 | Waitlist "seat" is bookkeeping only | 4 | IMPLEMENTED AND VERIFIED | `ChairAllocationTests.WaitlistSeat_AllocatesChairs`; `ReservationHoldJobTests.WaitingListPromotion_...` (BD-32, API only; promote buttons = wave 2 pending) |
| FLR-020 | P2 | OrderItem.ChairId never validated | 4 | IMPLEMENTED AND VERIFIED | `ChairAllocationTests` (33 P4 Task 4) |
| FLR-022 | P3 | DB chair-conflict message does not name the chair | 4 | IMPLEMENTED AND VERIFIED | Api `TableBillLetterChairSeatingTests` (`CHAIR_CONFLICT` naming C2); `ChairScenarioTests.ConcurrentSelection...NamingTheChair` |
| FLR-024 | P3 | Reducing table capacity deletes allocation history | 4 | IMPLEMENTED AND VERIFIED | `ChairHistoryTests.ReducingCapacity_KeepsAllocationHistory` |
| FLR-025 | P3 | Group A's order id broadcast to every terminal | 4 | IMPLEMENTED AND VERIFIED | `ChairHistoryTests.TableStatusEvent_HasNoOrderIdentity` |
| FLR-005 | P1 | Chair resolution scoped to one table; joined companions' chairs unusable | 5 | IMPLEMENTED AND VERIFIED | `JoinedTableOrderTests` (11); Client `WaiterScreensTests.JoinedTables` |
| FLR-006 | P1 | JoinTables groups never released at settle/cancel | 5 | IMPLEMENTED AND VERIFIED | `JoinedTableSettlementTests` (6); `MergedTableScenarioTests.OwnerScenario_TenGuests...` |
| FLR-009 | P1 | Equal-share order split rewrites real items (+ STK-011) | 5 | IMPLEMENTED AND VERIFIED | `EqualShareTests` (5) |
| FLR-014 | P2 | Concurrent merge/join can create a cycle | 5 | IMPLEMENTED AND VERIFIED | `TableGroupPersistenceTests`, Domain `TableGroupTests`, `MergedTableScenarioTests.ConcurrentMergeRequestsForTheSameTable_OneWins` |
| FLR-015 | P2 | Three overlapping merge workflows with divergent rules | 5 | IMPLEMENTED AND VERIFIED | `TableGroupCommandTests` (21 incl. MT6 theory); Api `TableGroupApiTests` |
| FLR-016 | P2 | MoveOrder leaves merged companions on an empty primary | 5 | IMPLEMENTED AND VERIFIED | `TableGroupCommandTests`, `JoinedTableSettlementTests` |
| FLR-021 | P2 | Join/merge ignores reservations on the companion | 5 | IMPLEMENTED AND VERIFIED | `TableGroupCommandTests.JoinScenarios` (reserved companion, manager override) |
| FLR-023 | P3 | Migration backfill risks | 5 | IMPLEMENTED AND VERIFIED | `MigrationBackfillTests`; fpg-migration: 19 migrations on a COPY of the local dev DB, 34/34 checks, plus a synthetic legacy-shape trial. Not a real client database |
| DRF-001 | P1 | One draft slot per table + one shared takeaway + one shared delivery | 6 | IMPLEMENTED AND VERIFIED | Client `DraftIdentityTests` (12), `WaiterDraftIdentityScreensTests`; Desktop `DraftIdentityTests` |
| DRF-003 | P1 | Android cannot resume/edit/send a server-held draft (= ORD-003) | 6 | IMPLEMENTED AND VERIFIED | Client `WaiterHeldOrderScreensTests` (6) |
| ORD-003 | P1 | Android sends server drafts through Append; server refuses | 6 | IMPLEMENTED AND VERIFIED | `WaiterHeldOrderScreensTests`; Desktop `HeldOrderTests` |
| DRF-004 | P2 | Drafts not scoped to signed-in user; survive sign-out | 6 | IMPLEMENTED AND VERIFIED | `DraftIdentityTests` (Client, Desktop) |
| DRF-005 | P2 | Stale draft restored for the next party at the same table | 6 | IMPLEMENTED AND VERIFIED | Client `WaiterStaleDraftScreensTests` (6); Desktop `StaleDraftTests`; Application `OccupancyStampTests` |
| DRF-006 | P2 | Pending-uncertain sends shown as "unsent" | 6 | IMPLEMENTED AND VERIFIED | Client `WaiterPendingDraftScreensTests` (9); Desktop `PendingDraftTests` |
| DRF-007 | P3 | Table route saves draft under one id, loads under another | 6 | IMPLEMENTED AND VERIFIED | `DraftIdentityTests` |
| ORD-007 | P2 | No qty reduction / modifier / note correction after submit | 8 | IMPLEMENTED AND VERIFIED | Domain `OrderItemAmendTests` (11), `KitchenPhase8Tests`; Application `KitchenFlowTests` (amend); Client `WaiterScreensTests.AndroidWave` |
| ORD-008 | P2 | No supplemental bill / withdraw path for append after bill request or payment | 6 | IMPLEMENTED AND VERIFIED | `AppendRulesTests` (14); Api `OrderAppendRulesApiTests`, `OrderAndBillingRoutesApiTests` (`ORDER_PAID` -> supplemental) |
| ORD-009 | P3 | `/orders/{id}/submit` not [Idempotent] | 6 | IMPLEMENTED AND VERIFIED | Api `OrderAppendRulesApiTests` (idempotent submit); 33 P6 Task 3 |
| ORD-010 | P3 | Append loser gets generic conflict; cart must be resent by hand | 6 | IMPLEMENTED AND VERIFIED | 33 P6 `AppendConflictDto` tests; Client `WaiterAppendRulesScreensTests` |
| RT-002 | P2 | Android hold and send share one pending key | 6 | IMPLEMENTED AND VERIFIED | Client `WaiterPendingDraftScreensTests` |
| RT-010 | P3 | Android drafts lose order type/delivery details (-> DRF-001) | 6 | IMPLEMENTED AND VERIFIED | `DraftIdentityTests` |
| SEC-004 | P2 | Order edit lock enforced only on append | 6 | IMPLEMENTED AND VERIFIED | `AppendRulesTests` (`ORDER_LOCKED`); Api `OrderAndBillingRoutesApiTests` |
| KIT-003 | P1 | `/orders/{id}/serve` bypasses pickup authz | 8 | IMPLEMENTED AND VERIFIED | Application `KitchenTests.Serve...` (second waiter FORBIDDEN); Api `KitchenPickupOwnershipApiTests` (4), `CapabilitiesApiTests` |
| SEC-005 | P2 | Any waiter can pick up any waiter's ticket | 8 | IMPLEMENTED AND VERIFIED | Api `KitchenPickupOwnershipApiTests` (403, ticket stays Ready, no audit row; manager = `ManagerOverride`) |
| KIT-005 | P2 | Recall: single tap, no reason/authz, waiter not told | 8 | IMPLEMENTED AND VERIFIED | Domain `KitchenPhase8Tests`; Application `KitchenFlowTests` (recall); Client `KitchenRecallApprovalTests` (7) |
| KIT-006 | P2 | Amendments = whole-line cancel only; prepared/wasted not modelled | 8 | IMPLEMENTED AND VERIFIED | `KitchenFlowTests` (Restock/Waste, started food, `PreparedCancelled` ledger); Desktop `CancelItemDispositionTests` (6), `CompletedOrdersTests` |
| KIT-007 | P2 | Monitoring boards not live for Manager/Admin; Android no poll (= RT-005) | 8 | IMPLEMENTED BUT NOT VERIFIED | Monitoring query pinned only incidentally (`SettleKitchenMatrixTests`); Manager/cashier event delivery and Desktop KDS poll-while-hub-down have no test |
| RT-005 | P2 | Android kitchen board has no safety-net reload -> KIT-007 | 8 | IMPLEMENTED BUT NOT VERIFIED | Android 15 s down-poll coded (Table details, Order builder); no test; Home page timer not built |
| KIT-008 | P2 | KDS card missing required fields; uncollected ready food never escalated | 8 | IMPLEMENTED AND VERIFIED | Client `KitchenUncollectedAndMotionTests` (uncollected/flash classes); Domain `MenuPhase11Tests` (station reminder semantics). Desktop KDS flash has no test |
| KIT-010 | P3 | KOT header rebuilt from live data (not immutable) | 8 | IMPLEMENTED AND VERIFIED | Domain `KitchenPhase8Tests` (header snapshot); `MigrationBackfillTests` (header backfill) |
| ORD-006 | P1 | Cancellation never prints a cancellation slip; original ticket mutated (= PRN-005) | 8 | IMPLEMENTED AND VERIFIED | Domain `KitchenPhase8Tests` (KitchenVoidTicket slip, reason, waste); `TemplateTests`/Api `DocumentsApiTests` (4th template `KotAmendment`). No physical printer |
| PRN-005 | P2 | Cancellations/amendments never print at station -> ORD-006 | 8 | IMPLEMENTED BUT NOT VERIFIED | Slip document tested (see ORD-006); automatic print at the station on cancel has no test and no printer was used |
| PRN-001 | P1 | KOT auto-print depends on live SignalR; offline kitchen never prints; double print | 8 | IMPLEMENTED BUT NOT VERIFIED | Double-print half pinned (`PrintLogTests.ConcurrentReprints_...`, Desktop `PrintQueueTests.KotAutoPrint_FiresOnlyForTheDevicesStation`); the hub-down reconcile half has no test; no printer |
| PRN-002 | P1 | Failed first print consumes copy 1 -> real first copy says DUPLICATE | 8 | IMPLEMENTED AND VERIFIED | `PrintLogTests.AFailedPrintKeepsItsNumber_AndTheRetryTakesTheNextOne`, `FirstCopyIsTheOriginal_...` |
| RT-008 | P3 | Station-bound kitchen screens get all stations after reconnect | 8 | IMPLEMENTED BUT NOT VERIFIED | Coded P17; kitchen station audiences still by role name (39 not-reached list); no test |
| BIL-009 | P2 | No "no-kitchen" items | 9 | IMPLEMENTED AND VERIFIED | Domain `MenuPhase11Tests` (`RequiresPreparation`); Desktop `QuickBillTests` (2) |
| BIL-010 | P1 | Android has no cashier workspace (scope per BD-17) | 9 | OWNER DECISION REQUIRED | BD-17 default: no payment collection on Android; Desktop is the cashier terminal. Owner to confirm closure |
| BIL-011 | P2 | Cashier workspace missing destinations; overlapping nav | 9 | IMPLEMENTED AND VERIFIED | Desktop `CashierWorkspaceTabsTests` (12), `CashierWorkspaceViewModelTests`, `CashierWorkspaceLayoutTests`; p20 screenshots (layout defects found and fixed) |
| BIL-012 | P2 | Combined billing impossible once any bill is requested | 9 | IMPLEMENTED BUT NOT VERIFIED | Combine accepting split orders is listed "not covered" in p19-app; earlier combine tests do not pin this case |
| PAY-004 | P2 | "Payment successful - receipt not printed" not first-class | 9 | IMPLEMENTED AND VERIFIED | Desktop `BillingViewModelTests.APrinterThatFailsAfterPayment_StillShowsPaid_...`; Api `PaymentRetryAndReceiptApiTests`; `CashierMoneyFlowTests` |
| BIL-002 | P1 | Partly paid bill cannot be corrected/voided/refunded | 10 | IMPLEMENTED AND VERIFIED | `PaymentFlowTests` (reversal, replay by key, `PAYMENT_NOT_REVERSIBLE`); Domain `BillPhase10Tests`; Desktop `CashierMoneyActionsTests` (19) |
| BIL-003 | P2 | Reopening an invoiced bill needs no reason | 10 | IMPLEMENTED AND VERIFIED | `BillingTests.Reopen...` (reason required, p19-app row 6) |
| BIL-004 | P1 | Split moves whole lines only; parts can drift from payable | 10 | IMPLEMENTED AND VERIFIED | `PaymentFlowTests` (split by quantity, exact sums), Domain `BillPhase10Tests`. The read-only `payment-plan` endpoint has no test |
| BIL-005 | P2 | One bill discount; predefined discounts bypass cashier cap | 10 | IMPLEMENTED AND VERIFIED | `PaymentFlowTests` (line discount cap, approver kept; worked GST example); Domain `BillPhase10Tests` (also fixed the zero-discount bug) |
| BIL-006 | P2 | Invoice never shows IGST; GSTR-1 does | 10 | IMPLEMENTED BUT NOT VERIFIED | GSTR-1 IGST tested (`GstReportTests.InterStateInvoices_UseIgst...`); invoice document IGST lines have no test |
| BIL-007 | P2 | Seller identity + HSN read live, not snapshotted (= RPT-006) | 10 | IMPLEMENTED AND VERIFIED | `HistoricalDocumentTests` (fpg-billing), `GstReportTests.TheHsnSummary...`, Domain `BillPhase10Tests` (seller snapshot). `SELLER_GSTIN_CHANGED` warning untested |
| BIL-008 | P3 | Invoice period uses server local time + calendar year | 10 | IMPLEMENTED AND VERIFIED | Domain `BillPhase10Tests.PeriodKey_FinancialYearRestartsInApril_...` (8 cases), `InvoiceNumbers_RestartPerPeriod_...` (BD-11 still CA-pending) |
| PAY-001 | P1 | Non-cash payments need no shift, carry no shift id (= SHF-003) | 10 | IMPLEMENTED AND VERIFIED | `ShiftTests.CashWithoutAShift..._AndSoIsCard_UnlessTheSettingIsOff`; Api tests with `SHIFT_REQUIRED` |
| PAY-002 | P1 | Cash goes to device's shift whoever is signed in (= SHF-002) | 10 | IMPLEMENTED AND VERIFIED | `ShiftTests.TwoTerminalsPayingAtOnce`, `CashierMoneyFlowTests` (each part in the taking cashier's shift) |
| PAY-003 | P2 | Manual UPI/card indistinguishable from verified gateway | 10 | IMPLEMENTED AND VERIFIED | `PaymentFlowTests` (Pending counts nowhere, verify, reject); Domain `BillPhase10Tests`. No real gateway exists; verification is by hand |
| PAY-005 | P3 | Non-cash reconciliation hard-codes UPI and CARD | 10 | IMPLEMENTED AND VERIFIED | Desktop `DayEndSummaryAndOutstandingTests` (other methods, badges); Domain `CashShiftPhase10Tests` |
| SHF-002 | P1 | -> PAY-002 | 10 | IMPLEMENTED AND VERIFIED | as PAY-002 |
| SHF-003 | P1 | -> PAY-001 | 10 | IMPLEMENTED AND VERIFIED | as PAY-001 |
| SHF-004 | P1 | Closed (Z) shift reports recomputed live | 10 | IMPLEMENTED AND VERIFIED | `MoneyScenarioTests` (closed Z report stays as printed, FromSnapshot) |
| SHF-005 | P1 | Refund after day-end needs day reopen; refunds rewrite sale day | 10 | IMPLEMENTED AND VERIFIED | `MoneyScenarioTests` (refund after day-end), `DayEndTests`, `PeriodCloseTests`; fpg-billing refund after shift close |
| SHF-006 | P2 | Cash movements / non-till collections not idempotent | 10 | IMPLEMENTED BUT NOT VERIFIED | No test names a movement replay by key; refund replay by key is tested (`MoneyScenarioTests`) |
| SHF-007 | P2 | Variance and reopen leave no adjustment record | 10 | IMPLEMENTED AND VERIFIED | `MoneyScenarioTests` (shortage becomes an adjustment), Domain `CashShiftPhase10Tests` (9), `MigrationBackfillTests` |
| SHF-008 | P3 | Close/handover ignore bills the cashier still handles | 10 | IMPLEMENTED BUT NOT VERIFIED | Desktop shift warnings coded; no test pins the warning |
| STK-001 | P1 | Cancelling an order restocks cooked/served food | 11 | IMPLEMENTED AND VERIFIED | `KitchenFlowTests` (started food written off, `PreparedCancelled` ledger; production gap found and fixed in p19-app); Application `OrderTests.PreparingOrders_CanBeCancelledOnlyByAManagerWithAReason` |
| STK-002 | P1 | Cancelling an item restocks while ticket Preparing | 11 | IMPLEMENTED AND VERIFIED | `KitchenFlowTests`, Desktop `CancelItemDispositionTests` |
| STK-006 | P1 | Import "blank tax uses default" - no default -> 0% GST | 11 | IMPLEMENTED AND VERIFIED | `ImportTests` (default tax required, BD-22); Api `ImportAndUpdatesApiTests` |
| STK-004 | P2 | Sold-out switch and stock count share one flag | 11 | IMPLEMENTED AND VERIFIED | Domain `MenuPhase11Tests` (`ManuallyUnavailable`, BD-20); `MigrationBackfillTests` |
| STK-005 | P2 | Import undo deletes ledger rows, overwrites live count | 11 | IMPLEMENTED AND VERIFIED | `ImportTests` (undo never rewrites ledger). Known nit: undone created dish keeps its count (p19-app suspicious 2) |
| STK-007 | P2 | Re-import with stock columns resets live counts mid-service | 11 | IMPLEMENTED AND VERIFIED | `ImportTests` (re-import keeps live counts) |
| STK-008 | P3 | Tracking-off writes no ledger row | 11 | IMPLEMENTED AND VERIFIED | `StockRulesTests.AnItemWithoutStockTracking_NeverChangesACount_NorWritesALedgerRow` |
| STK-009 | P3 | Non-deterministic reservation order (deadlock), stale approx ledger, first shortage only | 11 | IMPLEMENTED AND VERIFIED | Api `StockRaceApiTests.FourteenCaptainsRacingForNinePortions_NeverOversell...`, `StockAcceptanceApiTests` ("Only 1 portion ... available") |
| STK-010 | P3 | Docs contradict code/template | 11 | IMPLEMENTED AND VERIFIED | `ImportTests.MenuTemplateWorkbook_...` pins the template; docs/ops/12 reconciled (38 carried-over) |
| STK-011 | P3 | Equal-split share lines carry real MenuItemId -> phantom restock (-> FLR-009) | 5 | IMPLEMENTED AND VERIFIED | `EqualShareTests` |
| STK-012 | P3 | Menu export / template round-trip missing; no image/subcategory columns | 11 | PARTIALLY IMPLEMENTED | Export columns, `Category.ParentId`, stock-unit weights, `StockChanged` on import built (Domain `MenuPhase11Tests`, `MenuTests`). NOT built: importer does not read Parent category / Image file back |
| SEC-001 | P1 | Device identity client-asserted + optional -> revocation/licence bypass | 12 | OWNER DECISION REQUIRED | Mechanism verified: Api `DeviceSecretApiTests` (8), `DeviceCredentialChannelsApiTests` (9, HTTP + hub, both modes), Desktop `DeviceEnrolmentTests`, Application `DeviceSecretMigrationTests`. Enforcement is OFF by default; flip `Security.DeviceCredentialsEnforced` only when `GET api/admin/devices/credential-readiness` says ready |
| SEC-002 | P2 | Permission revocation takes up to 60 min; hub groups never re-evaluated | 12 | IMPLEMENTED AND VERIFIED | Api `ApprovalBindingAndClaimsApiTests` (role-permission change applies on the next call). 30 s cache TTL and hub-group move untested |
| SEC-003 | P2 | ~30 endpoints + all realtime audiences use role names | 12 | IMPLEMENTED AND VERIFIED | Api `ControllerAuthorizationAnnotationTests` (no `[Authorize(Roles)]`), `AuthorizationMatrixTests` (every cell over HTTP); Application `PrintLogTests` (permission audiences). Kitchen station audiences still by role name |
| SEC-006 | P3 | Approval tokens unbound; anonymous approval endpoint -> manager lockout | 12 | IMPLEMENTED AND VERIFIED | Application `ApprovalBindingTests` (3), Api `ApprovalBindingAndClaimsApiTests` (7) |
| SEC-007 | P3 | Admin passes every policy by role | 12 | IMPLEMENTED AND VERIFIED | `ValidatorTests.RolePermissionMap_...`, `AuthorizationMatrixTests`, `ApprovalBindingTests` (Admin without the permission row cannot approve) |
| SEC-008 | P3 | No server-provided action capabilities | 12 | IMPLEMENTED AND VERIFIED | Api `CapabilitiesApiTests` (5); Client `WaiterScreensTests.AndroidWave`; Desktop `CashierMoneyActionsTests` |
| SEC-010 | P2 | `.tokcache.json` in history (expired tokens; rotation needs owner OK) | 12 | OWNER DECISION REQUIRED | fpg-security section 4 (masked): file removed from tree; 7 expired JWTs verify against the dev signing key; two developer DB passwords remain in reachable history. Rotation and any history purge not done (runbook docs/ops/13). Owner must rotate and enable secret scanning |
| SEC-011 | P3 | Android cleartext + user CAs trusted | 12 | IMPLEMENTED AND VERIFIED | Api `TransportSecurityConfigTests` (2); p21-android (release APK system CAs only, LAN cleartext documented) |
| SEC-012 | P3 | CI dependency scan covers only Api + Client.Shared | 12 | IMPLEMENTED BUT NOT VERIFIED | CI workflow and `.github/dependabot.yml` exist; no CI run was observed. CI result is a pending placeholder |
| SEC-013 | P3 | Android release keystore password handling | 21 | BLOCKED | Needs the owner's release keystore and password; the 0.2.0 APK is debug-signed only (p21-android) |
| UIX-012 | P3 | Status tokens incomplete; two pairs indistinguishable | 13 | IMPLEMENTED AND VERIFIED | Client `StatusChipTests` (28), Domain `PhaseAdditionsTests` (StatusStates), Desktop `ThemeTokenContractTests`; p20 screenshots eyeballed in part. Available = Ready and Occupied = Ordering share a hue by ruling |
| UIX-006 | P3 | Nav focus state, fill-only active indicator, focus ring overlap | 13 | IMPLEMENTED BUT NOT VERIFIED | No test; p20 sidebar screenshots eyeballed only |
| AND-008 | P3 | Reduced-motion coverage partial | 13 | IMPLEMENTED AND VERIFIED | Client `KitchenUncollectedAndMotionTests` (CSS rules); Desktop ProgressBar fix found by `ScreenRenderingTests` (p19-desktop). Android WebView setting not checked on a device |
| UIX-001 | P1 | Window minimum 1024x680 exceeds effective screen at 125 %/200 % | 14 | IMPLEMENTED AND VERIFIED | `ScreenRenderingTests.KeyScreens_RenderAtSupportedResolutionsAndDpi_...` incl. 960x600@192; p20 captures (34). No real monitor at 125/150/200 % |
| UIX-002 | P2 | Sidebar never collapses; dead collapse code | 14 | IMPLEMENTED AND VERIFIED | Desktop `Sidebar_AutoCollapsesBelow1440`; p20 rail screenshots |
| UIX-003 | P2 | Connection/terminal/version shown 2-3x; duplicate bells | 14 | IMPLEMENTED BUT NOT VERIFIED | No test; p20 dashboard screenshots eyeballed |
| UIX-004 | P2 | Top bar lacks breadcrumb, business date, shift, quick actions | 14 | IMPLEMENTED BUT NOT VERIFIED | `TopBarSearch_ShrinksOnNarrowWindows_...` covers only the search width |
| UIX-005 | P3 | Shell overlays not modal to whole window | 14 | IMPLEMENTED BUT NOT VERIFIED | No test; not eye-checked |
| UIX-007 | P2 | Admin nav flat 35 items; footer ~200 DIP | 14 | IMPLEMENTED AND VERIFIED | Desktop `NavigationGroupTests.Admin_SeesTheEightGroupsInOrder_...` |
| UIX-008 | P2 | Money/time columns left-aligned, sorted as strings | 14 | IMPLEMENTED BUT NOT VERIFIED | Formatting tests exist (`Money_UsesIndianDigitGrouping`); column alignment and numeric sort have no test |
| UIX-009 | P2 | Grids clip columns at 1024 | 14 | PARTIALLY IMPLEMENTED | Horizontal scrollbar and editor drawer coded; p20 fixed clipped cells (dashboard, devices) by hand. Column MinWidth trims not done; real overlay drawer behaviour not verified (p20) |
| UIX-010 | P3 | Inconsistent loading/empty/error states | 14 | PARTIALLY IMPLEMENTED | DataPage on 24 grid views; not on Users, Devices, Active orders, Kitchen stock (ruling), Denominations, widgets, Gst hub, Reports, Import errors |
| UIX-011 | P3 | Page headers hand-rolled on 30/40 pages | 14 | PARTIALLY IMPLEMENTED | PageHeader on 14 headers; filter-toolbar headers left by ruling; others not converted |
| AND-001 | P2 | No nav rail on tablets; bottom bar stretched | 15 | IMPLEMENTED BUT NOT VERIFIED | bUnit sees breakpoint flags only; emulator spot-check of 600x960 order builder (p21-android), not a test |
| AND-002 | P2 | Order builder single-column on tablets | 15 | IMPLEMENTED BUT NOT VERIFIED | Emulator spot-check at 800x1280 and 1280x800 (p21-android screens); no automated layout test |
| AND-003 | P2 | Kitchen/waiter top bar overflow at 320/360 px | 15 | IMPLEMENTED BUT NOT VERIFIED | Not run at 320/360 (34); Android UI verification pending |
| AND-004 | P2 | IME insets ignored under edge-to-edge | 15 | IMPLEMENTED BUT NOT VERIFIED | Fix applied from API 30 and seen working on emulator API 34 (p21-android fix 2); no test, no real phone |
| AND-005 | P3 | px-only type; pinch zoom disabled | 15 | IMPLEMENTED BUT NOT VERIFIED | No test, no device |
| AND-006 | P3 | Role/multi-role coverage of Android shell | 15 | IMPLEMENTED AND VERIFIED | Client `ShellModeAndBackTests` (31: `ShellModes.ForRoute/MayOpen`, route guard, More sheet) |
| AND-007 | P3 | Hardware Back ignores open sheets | 15 | IMPLEMENTED AND VERIFIED | Client `ShellModeAndBackTests` (`ShellState.HandleBackAsync`, BackLayer). The Activity's hardware Back is not tested |
| RT-003 | P2 | Desktop table map full reload per event; drop-if-busy without trailing refresh | 17 | IMPLEMENTED AND VERIFIED | Desktop `TableMapViewModelTests` (coalesced reload, newer event kept) |
| RT-004 | P2 | Android pages: concurrent reloads, last-response-wins | 17 | IMPLEMENTED BUT NOT VERIFIED | No test names the guard |
| RT-006 | P2 | No gap detection for dropped events | 17 | IMPLEMENTED AND VERIFIED | Desktop `ReconnectCoordinatorTests.Reconnect_RefreshesPage_ReloadsShellData_AndMarksTheGapOnce`; Api `SeatGroupOrders_ReachEveryRoleLive_AndAClientThatWasOffline_CatchesUpAfterReconnecting` |
| RT-007 | P2 | Desktop reconnect refresh skips non-IRefreshable pages (order builder) | 17 | IMPLEMENTED AND VERIFIED | `ReconnectCoordinatorTests` (page that cannot refresh still marks the gap); Desktop `OrderBuilderViewModelTests` (`ARestoredUnconfirmedSend_Replays...`) |
| RT-009 | P3 | Reconnected multicast awaits only last handler | 17 | IMPLEMENTED BUT NOT VERIFIED | No test |
| RPT-002 | P1 | Sales vs collections use different clocks | 18 | IMPLEMENTED AND VERIFIED | `MoneyScenarioTests` (reports of a seeded day equal raw sums), `ReportTests.DailySales_SplitsBillsByBusinessDay_AndNetsRefunds` |
| RPT-003 | P1 | GST return dates invoices by settlement; omits unpaid invoices | 18 | IMPLEMENTED AND VERIFIED | `GstReportTests`, `PeriodCloseTests` (BD-08/09 dating), `MoneyScenarioTests` (outstanding = invoiced minus paid) |
| RPT-004 | P2 | Cancellations report drops takeaway/delivery; misstates value | 18 | IMPLEMENTED BUT NOT VERIFIED | `ReportTests.Cancellations_AndKitchenAverages_...` pins timestamps only; takeaway/delivery inclusion has no test |
| RPT-005 | P2 | Floor performance "Orders" not limited to window | 18 | IMPLEMENTED BUT NOT VERIFIED | Api `TableChairOrderAcceptanceTests` reads the report; the window bound is not pinned |
| RPT-006 | P2 | Historical documents read live master data -> BIL-007 | 10 | IMPLEMENTED AND VERIFIED | `HistoricalDocumentTests` (fpg-billing: issued values survive master-data edits). Receipt method label/footer read live by ruling |
| RPT-007 | P2 | No outstanding/receivables report | 18 | IMPLEMENTED AND VERIFIED | `MoneyScenarioTests` (outstanding), Desktop `DayEndSummaryAndOutstandingTests` (Outstanding screen) |
| RPT-008 | P2 | Day-end mixes shift business day and payment window | 18 | IMPLEMENTED AND VERIFIED | `DayEndTests`, `MoneyScenarioTests`, Desktop `DayEndSummaryAndOutstandingTests.NoShiftPayments_FromTheSummaryExceptions_...` (red first) |
| RPT-009 | P3 | Waiter AOV mixes gross and split parts | 18 | IMPLEMENTED BUT NOT VERIFIED | No test |
| RPT-010 | P2 | Receipt business date / invoice period ignore cut-off | 18 | IMPLEMENTED AND VERIFIED | `ReportTests.DayOf_StartsTheBusinessDayAtTheConfiguredLocalTime`, Domain `PhaseAdditionsTests` (BusinessTimeZone), `BillPhase10Tests` (PeriodKey) |
| PRN-003 | P2 | One serial print queue per terminal; dead printer delays all | 18 | IMPLEMENTED BUT NOT VERIFIED | Desktop `PrintQueueTests.AFailingPrinter_IsRetried...` covers retry only; per-printer lanes and breaker have no test; no printer |
| PRN-004 | P2 | "Printed" = bytes accepted; no printer status | 18 | IMPLEMENTED BUT NOT VERIFIED | Needs a physical printer; no test |
| PRN-006 | P2 | No cash drawer support | 18 | IMPLEMENTED BUT NOT VERIFIED | Settings UI tested (`PrinterSettingsViewModelTests`: drawer option only for thermal printers); no drawer hardware |
| PRN-007 | P2 | Print failure state volatile; Android "Printed" when PDF opens | 18 | PARTIALLY IMPLEMENTED | Server-side persisted status tested (`PaymentRetryAndReceiptApiTests`, `PrintLogTests`). Android half (PDF open counted as printed) not changed |
| PRN-008 | P3 | Printer routing + duplicate-request gaps | 18 | IMPLEMENTED AND VERIFIED | Desktop `PrinterSettingsViewModelTests` (per-station printers, 9); `PrintLogTests.ConcurrentReprints_...` |
| PERF-001 | P3 | Finalize serialises: ceiling about 43 bills/s; flat out 30+ devices p95 2-5 s | 16 | PARTIALLY IMPLEMENTED | Cause proved (InvoiceCounters row lock); Phase 20: finalize p95 flat out 2.2 s -> 0.20 s at 30 clients, 4.5 s -> 1.08 s at 50. Re-measured on the final 0.3.0 build 2026-12-04 (25 section 8): finalize p95 0.17 s at 30 clients, 0.74 s (0.80 s in a second, instrumented run) at 50 flat out, 0 errors, realistic pace 24 ms; 3 statements + COMMIT now run under the counter lock; lock waits still 100 % the counter upsert (avg 2-2.7 blocked backends at 50 flat out). No further code change (ruled: gain only above about 25 bills/s, numbering integrity first). Gap-free 0 gaps, 0 duplicates and GrandTotal = sum of payments in 8 further runs incl. a 60-minute soak of 24,132 bills. NOT closed: 50 flat out p95 0.74-0.80 s is borderline against 750 ms, 27.2 bills/s (baseline 43), burst-50 cold request bill 0.89 s (submit 0.73 s). New, same row: table map p95 +34 % to +171 % under flat-out load since Phase 20 (35 ms realistic, 344 ms at 50 flat out, inside 500 ms; likely the paid-seated query, no A/B); first Excel export after a restart 4.5 s (limit 2 s; warm 0.04 s). Soak 60 min medium: 0 errors, no leak signature (working set +15 MB, private +19 MB), p95 drift +45 % overall (35 to 51 ms, mostly the write steps) |

## Requirement gaps without a defect ID
Tracked row by row in `13_REQUIREMENT_VERIFICATION_MATRIX.md` (WT1-5, MT3, CA1-4, KT2, PS2, RP1, PF1, SC1, UX9 and every other ID of 04).

## Pending placeholders (to be filled by the parallel agents; nothing below is a result)
- **pending: wave 2** - waiter "My tables" cards for paid orders with outstanding food (fpg-kitchen "Not done"; follow-up of KIT-004 and WT2/WT4) and waitlist promote buttons (FLR-019 UI). Rows stay as above until wave 2 is merged and tested.
- **pending: UI verification** - Windows (34 UX10 cells, real DPI, touch, maximize) and Android emulator/device (34 UX11): decides AND-001..005, UIX-003..006, UIX-009.
- **performance + soak: DONE 2026-12-04** on the 0.3.0 build, see 25 section 8 (PERF-001 stays PARTIALLY IMPLEMENTED; a multi-hour soak, the real LAN and every client-side number are still not measured).
- **pending: release builds / CI** - 0.2.1 client installer run, Authenticode, release-signed APK (SEC-013), CI result (SEC-012).
