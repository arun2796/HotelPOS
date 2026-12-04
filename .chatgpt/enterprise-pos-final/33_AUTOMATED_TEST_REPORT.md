# 33 Automated Test Report

> **RECONCILED 2026-12-04:** latest results are the "Final runs" section at the end of this file (wave 2, UI verification, CI hang fix, duplicate-event fix, CI green on main @ 9f5c82c); the wave-1 gate on @ 221e23b is the section before it. Phase 19 and 20 sections below are the test-phase record; sections "NO TESTS WRITTEN OR RUN" (Phases 7-18, wave) are history: those phases were tested in 19-20 (`evidence/p19-*-notes.md`).

One section per gate. Test counts are context, not evidence of quality: the evidence is the named tests that failed
before a fix and pass after it. Logs are in `evidence/`.

## Phase 0 baseline — `main` 6e770eb (2026-12-02)
Build: OK, 0 errors, 5 warnings, 5 m 18 s (`evidence/phase0-build.log`).

| Project | Passed | Failed | Skipped |
|---|---|---|---|
| Domain | 451 | 0 | 0 |
| Application | 358 | 0 | 0 |
| Api | 269 | 0 | 0 |
| Client | 297 | 0 | 0 |
| Desktop | 542 | 0 | 2 |
| **Total** | **1917** | **0** | **2** |

## Phase 2B gate — P0 containment, `feature/enterprise-restaurant-pos-final` @ ba39ea3 (2026-12-02)
Build: OK, 0 errors, 5 warnings, 4 m 47 s (`evidence/p2b-build.log`). Projects run one at a time on an idle PC
(`evidence/p2b-test-*.log`, `evidence/p2b-summary.txt`).

| Project | Passed | Failed | Skipped | Δ vs baseline | Run time |
|---|---|---|---|---|---|
| Domain | 456 | 0 | 0 | +5 | 6 s |
| Application | 369 | 0 | 0 | +11 | 7 m 11 s |
| Api | 270 | 0 | 0 | +1 | 2 m 0 s |
| Client | 302 | 0 | 0 | +5 | 1 m 54 s |
| Desktop | 546 | 0 | 2 | +4 | 2 m 19 s |
| **Total** | **1943** | **0** | **2** | **+26** | |

The two skipped Desktop tests are the same two as in the baseline.

### Tests added, each seen failing before its fix
| Issue | Test (project) | Failed before because |
|---|---|---|
| SHF-001 | `ExpectedCash_AfterAFullCashRefund_StillMatchesTheDrawer` (Application) | drawer 2425, report 1900 |
| RPT-001 | `PaymentsReport_AfterAFullRefund_ShowsTheSaleTheRefundAndZeroNet` (Application) | sale dropped, net −525 |
| BIL-001 / KIT-002 | `CloseOnSettle_LeavesNewAcceptedAndPreparingTicketsOpen` ×3, `CloseOnSettle_ClosesAReadyTicketAsHandedOver`, `ApplyKitchenStatus_DoesNotDemoteAPaidOrder` (Domain); `SettlingATakeawayBeforeItIsCooked_…`, `SettlingADineInWithReadyFood_…` (Application) | takeaway ticket vanished at payment |
| ORD-001 | `AppendRetriedAfterALaterAppendCommitted_…`, `AppendKey_ReusedOnAnotherOrder_IsRefused_…` (Application) | fourth batch / key accepted on another order |
| KIT-001, ORD-004/005, STK-003 | `MergeOrdersTests` ×4 (Application) | ticket cancelled, draft merged, cancel-item crash at CancelOrderItem.cs:90 |
| FLR-001 | `Details_TableWithTwoGroups_…` (Client); `TableGroupsViewModelTests` ×2 (Desktop) | page fetched `/api/orders/1` by itself |
| DRF-002 / RT-001 / ORD-002 | `Builder_RestoredAfterALostReply_…`, `Builder_AConflictOnSend_…`, `Builder_OnASlotHoldingAnotherUnconfirmedSend_…`, `GuardedSaveAndRemove_…` (Client); `UncertainSend_IsNotErasedByOpeningAnotherBuilderOnTheSameSlot`, `GuardedSaveAndDelete_…` (Desktop); `AStateDependentConflict_IsNotReplayedOnceTheStateChanged_…` (Api); `LookupByKey_…` (Application) | slot overwritten and key lost; rebuilt request had no bill letter; key kept after rollback; 409 replayed |

### Existing tests changed
Two tests encoded the bug (they paid for uncooked food and expected a closed order or no pending ticket). They now cook and
serve the food before paying; their assertions are unchanged: `BillingTests.Refund_WithApproval_AddsANegativePayment_…` and
`ReportTests.Dashboard_SummarisesTheDay_…`. The reviewed authorization snapshot gained one line for `GET api/orders/by-key/{key}`.

### Flakiness seen
`ScreenRenderingTests.AllScreens_RenderWithoutXamlOrBindingErrors` (Desktop) timed out once during a slower full run
(5 m 36 s total) and passed alone (1 m 1 s), on a clean re-run (3 m 49 s) and at the gate (2 m 19 s). It has a 3-minute
limit and shares the PC with whatever else is running; not caused by the 2B changes.

### Not run / not covered
Android device and desktop screenshots, performance, load, real printers, multi-terminal Wi-Fi, installer, APK, clean-VM
install, backup/restore, the Phase 37 backfill with real data: all NOT VERIFIED (see 37).

## Phase 3 gate — 2026-12-02 (state machines; commits 37ec154, b7f7dcb, da5f70f, 6a090a6, f7ac25b)
Build `dotnet build HotelPOS.sln`: **0 errors**, 7 warnings (5 existing; 2 EF1002 from two new tests, fixed straight after).

| Project | Passed | Failed | Skipped | vs 2B gate | Duration |
|---|---|---|---|---|---|
| Domain | 638 | 0 | 0 | +182 | 5 s |
| Application | 378 | 0 | 0 | +9 | 7 m 23 s |
| Api | 270 | 0 | 0 | 0 | 2 m 14 s |
| Client | 306 | 0 | 0 | +4 | 2 m 2 s |
| Desktop | 548 | 0 | 2 | +2 | 3 m 42 s (clean re-run) |
| **Total** | **2140** | **0** | **2** | **+197** | |

Logs: `evidence/p03-build.log`, `p03-test-*.log`, `p03-summary.txt`.

### Tests added
| Issue | Tests (project) | Red first because |
|---|---|---|
| G5 / matrix | `TransitionMatrixTests` order 121 pairs, kitchen 36 pairs, enum guard (Domain) | passes by design against the code at the time (documentation task) |
| KT1 / KIT-009 | `Accept_MovesANewTicketDirectlyToPreparing_AndStampsStartedAt`, `LegacyAcceptedTicket_CanBeMarkedReady`, `LegacyAcceptedTicket_AcceptOrStartMovesItToPreparing_*` (Domain); `Accept_StartsPreparingAtOnce_*`, `LegacyAcceptedTicket_CanBeMarkedReady_AndStillDrivesTheOrder` (Application) | Accept moved to Accepted; Accepted could not go Ready |
| KIT-004 | `Complete_RecordsWaiterPickup`, `Complete_CanRecordAManagerOverride`, `HandOver_RecordsCounterHandover_OnlyFromReady`, `CloseOnSettle_RecordsSettledHandover`, `ATicketThatWasNeverCompleted_HasNoPickupKind` (Domain); `PickedHistoryForWaiter_ExcludesSettledHandovers` (Application) | no PickupKind / pickedByMe (compile error) |
| FLR-013 | `TableOccupancyTests` 16 cases (Domain; one mutation of the urgency order made 1 fail); `Floor.TableOccupancyTests` 6 (Application) | 4 of 6 failed on the old writers: B's submit hid A's Ready (Preparing shown), B's submit hid A's Billing, B's Ready ticket hidden while A cooked, guest count 4 instead of 3 after a non-pointer group paid |
| KIT-009 clients | `LegacyAcceptedTicket_SitsInPreparing_WithMarkReadyOnly_AndNoStartButton`, row Accepted->Preparing in `ColumnsAndActions_*`, `Details_ConfirmPickup_IsOfferedOnlyToWaitersAndManagers` x3 (Client); `KitchenBoard_HasNoStartButton_AndShowsAcceptedInPreparing`, `TableDetails_ConfirmPickup_IsNotOfferedToARoleTheServerRejects` (Desktop) | Accepted in New column with a Start action; cashier shown Confirm pickup |

### Existing tests changed (premise or removed member; assertion intent kept)
- Domain `Transitions_FollowTheTicketStateMachine` data: New->Accepted false, Accepted->Ready true (the spec removed one, the plan added the other).
- Domain `CloseOnSettle_LeavesNewAcceptedAndPreparingTicketsOpen(Accepted)`: builds a legacy Accepted row by reflection (Accept now cooks).
- Domain `Table_ShowsReady_WhileAnyTicketIsReady_AndOccupiedOnceServed`, `Table_FollowsTheOrder_AndCancellingRestoresWhatWasThereBefore`: same assertions through `TableOccupancy.Apply` / `EnsureCanTakeNewOrder` (the old writers were deleted).
- Application `Workflow_RecordsTimestamps_*` (StartedAt = accept time), `Cancellations_AndKitchenAverages_*` (no separate Start; prep average 23 instead of 20, total 25 and accept 2 unchanged).
- Api `StaffClientFlowTests`: ticket is Preparing after `/accept`.
- Client `KitchenBoardTests.Board()`: T05 is a New ticket (was Accepted in the New column), `EachStatus_OffersItsOwnBigButtons` expects `accept` for it.
- Desktop `AdminSession_IsReadOnlyMonitoring_*` and `KitchenSession_AcceptMovesToStart_*`: three assertions on `ShowStart` / `StartCommand` removed with the members (a reflection assertion in the new test pins their absence).

### Flakiness seen
Desktop run 1 of the gate script: 7 `KeyScreens_RenderAtSupportedResolutionsAndDpi_WithoutBindingErrors` rows timed out at the 3-minute limit in phase `init` with 0 passes (testhost idle). The run was stopped and Desktop re-run alone: 548 passed, 2 skipped. Cause not identified.

### Not run / not covered
Android device and desktop screenshots, performance, printers, multi-terminal Wi-Fi, installers, APK, clean VM, and the Phase 37 and 38 backfills with real data: NOT VERIFIED.

## Phase 4 Tasks 1-5 (in progress, 2026-12-02; Tasks 6-10 and the gate are done by a second agent)
Only the projects each task touched were run while working; the full five-project run is recorded at the end of Task 5 (see below once present).

### Tests added
| Task / issue | Tests (project) | Red first because |
|---|---|---|
| T1 schema | `Floor.ChairTests` 12 cases (Domain): Free -> Occupied -> PaidSeated -> Cleaning -> Free, Occupy refuses PaidSeated/Cleaning, guards, enum append-only, OrderChair release reason + hold; `SettingsTests.FloorSettings_*` 5 cases (Application) | compile error (new API); 3 settings cases failed without `SettingRules` |
| T2 FLR-004 | `Floor.ChairLifecycleTests` 14 cases (Application), `TableOccupancyTests` Cleaning x4 (Domain) | 7 of 14 failed against the old settle path (temporarily restored to prove it); Domain: compile error (no `cleaningChairCount`) |

### Existing tests changed (assertion follows the intended new behaviour; list for review)
- T2, Application `Floor.TableOccupancyTests.SettlingGroupA_LeavesTableBusyWhileGroupBIsSeated`: group A's chairs are `PaidSeated` after payment (were `Free`).
- T2, Api `TableBillLetterChairSeatingTests` (pay-one-bill test): chairs 3,4 are `PaidSeated` after payment, then the test calls `/departed` and asserts `Free` so the shared demo table is left clean for other tests.
- T2, Api `TableChairOrderAcceptanceTests.Acceptance_ChairPartyFlow_*`: `PaidSeated` and label "A 3/4" after payment, `/departed`, then `Free` and "A 1/4".
- T2, Api `authorization-matrix.txt`: +2 lines (`POST api/orders/{id}/departed`, `POST api/tables/{id}/chairs/clean`).

### Flakiness seen
`Acceptance_ChairPartyFlow_*` failed once at "chair events contain 1 and 3" (it waits for one SignalR signal, then asserts two events); passed on two re-runs; the wait is racy by construction, not related to this task.

### Task 3 (FLR-010, FLR-022)
| Tests | Red first because |
|---|---|
| `Floor.SeatingConcurrencyTests` 4 (Application); Client `ChairConflict_KeepsTheCart_AndNamesTheChair`; Api `TableBillLetterChairSeatingTests` +1 assertion (`CHAIR_CONFLICT` naming C2) | with the table lock disabled `TwoWaitersDifferentChairsSameTableConcurrently_BothSucceed` fails ("Bill A was just taken by another waiter"); the others failed to compile (no `ChairConflict`) |
Pre-existing failure observed when run alone, also at 27575b7: Client `WaiterScreensTests.Builder_ContinueOrder_PerItemDineInOrParcel_*` ("Uri to end with tables/5").

### Task 4 (FLR-002 part, FLR-017, FLR-019, FLR-020)
| Tests | Red first because |
|---|---|
| `Floor.ChairAllocationTests` 11 (Application); `Chair_AwaitingBillReturnsToOccupied_*` 4 (Domain); `OrderBuilderChairTests` 5 (Desktop) | the new API did not exist (compile errors); with chair allocation disabled 6 Application tests failed; with the desktop chair load disabled 3 Desktop tests failed |

Runs before the fixes below: Application full 406/412 (6 failures, all intended behaviour changes except the reopen bug), Api 262/270 (8 failures: 7 intended changes plus the matrix line).

### Existing tests changed in Task 4 (assertion intent kept; a paid party now stays seated until it departs)
- Application: `BillingTests.SplitPayment_SettlesAtTheTotal_*`, `WithoutAutoClose_TheOrderStaysPaidUntilClosed`, `Refund_WithApproval_*` (depart before "table Available"); `ReportTests.Dashboard_SummarisesTheDay_*` (depart before counting active tables); `ChairLifecycleTests.NewGroupCannotTakePaidSeatedChairs` (own Task 2 test, code `CHAIR_CONFLICT`).
- Api: `SplitBillApiTests.SplitBySeat_*`, `BillingApiTests.RequestBill_Reaches*`, `SeatGroupProductionApiTests` x2, `ReconciliationApiTests.ASplitDiscountedOrder_*` (POST `/departed` first); `TableChairOrderAcceptanceTests` (cleanup of the seated waitlist group); `FloorOverviewApiTests.OrderOverview_*` (the free table must not be T03, which the test occupies); `authorization-matrix.txt` +1.

### Task 5 (FLR-003, FLR-008, FLR-011, FLR-016 part)
| Tests | Red first because |
|---|---|
| `Floor.ChairChangeTests` 11 (Application) | the commands and request fields did not exist (compile errors); with the same-table refusal removed from `MoveOrder`, `MoveOrder_OnTheSameTable_IsRefused_NoChairIsOrphaned` fails ("move.IsFailure expected True"), which is the old behaviour that orphaned a chair |
Existing test changed: Api `SeatingLabelDocumentsTests` (the move request carries the order `RowVersion`); `authorization-matrix.txt` +1 line (`POST api/orders/{id:int}/chairs/change`).

## Phase 4 Tasks 1-5 run (end of Task 5, 2026-12-02)
Build `dotnet build HotelPOS.sln`: **0 errors**, 3 warnings (existing). Each project run once, one after the other, `evidence/p04-t5-*`:

| Project | Passed | Failed | Skipped | vs Phase 3 gate |
|---|---|---|---|---|
| Domain | 658 | 0 | 0 | +20 |
| Application | 423 | 0 | 0 | +45 |
| Api | 269 | 1 -> 0 | 0 | 0 (the 1 was the authorization-matrix line for `/chairs/change`, accepted; the 6 tests touched by the matrix and Task 4 re-run green: `AuthorizationMatrix`, `SeatingLabelDocuments`, `FloorOverview`) |
| Client | 308 | 0 | 0 | +2 |
| Desktop | 553 | 0 | 2 | +5 |
| **Total** | **2211 + 1 re-run = 2212** | **0** | **2** | **+72** |

Not run / not covered: Android device and desktop screenshots, performance, the Phase 37/38/39 backfills with real data, multi-terminal Wi-Fi, printers, installers, APK. The desktop chair picker is verified by view-model tests only, not by looking at the screen. NOT VERIFIED.
Pre-existing flakes seen in this work (not caused by it): Client `Builder_ContinueOrder_PerItemDineInOrParcel_*` fails when run alone (also at 27575b7), passes in the full run; Api `Acceptance_ChairPartyFlow_*` waits for one SignalR signal then asserts two events (failed once, passed on re-runs).

### Task 6 (FLR-012)
| Tests | Red first because |
|---|---|
| `Floor.DraftHoldTests` 7 (Application) | `ExpireDraftHoldsCommand` did not exist (compile error); passed on the first run after the implementation |
No existing test changed. Application Floor+Orders+Billing 165/165 and Api 270/270 after the change (`evidence/p04-task6-tests.txt`).

### Task 7 (FLR-018)
| Tests | Red first because |
|---|---|
| `Floor.ReservationIntegrityTests` 7 (Application) | `ReservationChair`/`ReservationChairs` did not exist (compile errors); all 7 passed on the first run after the implementation and migration |
Existing test changed: `ReservationTests.UpdateReservation_WithValidFields_UpdatesAndPublishes` party size 5 -> 4 (its table has 4 seats; the new capacity rule refuses 5), expected value changed with it.

### Task 8 (FLR-024, FLR-025)
| Tests | Red first because |
|---|---|
| `Floor.ChairHistoryTests` 4 (Application) | `ReducingCapacity_KeepsAllocationHistory` failed (chairs 3 and 4 were deleted and their links with them) and `TableStatusEvent_HasNoOrderIdentity` failed (the event carried the order id/number) before the change; the other two guard the refusals |
| `TableMapViewModelTests` +2 (Desktop) | written before the tile change; see evidence |
No existing test changed in this task.

### Task 9 (TC3, UX9)
| Tests | Red first because |
|---|---|
| Client `WaiterScreensTests.ChairGroups` 11 (bUnit + page) | `SeatedSummary`, `ChairTapRouting`, `ChairDto.StatusIcon` and the page actions did not exist (compile errors); the page test for the release action failed once for a wrong fixture (two groups open no order, FLR-001) and was fixed |
| Desktop `ChairGroupsTests` 7 | `SeatedText`, `ChairChips`, the commands and API methods did not exist (compile errors); two tests needed a one-group fixture (same FLR-001 rule) |
Flaky tests made deterministic without weaker assertions: Api `Acceptance_ChairPartyFlow_*` now waits until both chair events arrived (was: one signal, then two asserts); Client `Builder_ContinueOrder_PerItemDineInOrParcel_*` waits for the navigation after the send gate opens (failed alone, passed in the full run). Existing assertions unchanged. No other existing test changed in this task.

## Phase 4 gate (end of Task 10, 2026-12-02)
Build `dotnet build HotelPOS.sln`: **0 errors**, 5 warnings (test projects and a package advisory; none in production code). Each project run once, one after the other, `evidence/p04-*` (Domain re-run once after three domain tests were added; the first run is kept as `p04-test-Domain-before-domain-tests.log`):

| Project | Passed | Failed | Skipped | Phase 3 gate | Tasks 1-5 |
|---|---|---|---|---|---|
| Domain | 661 | 0 | 0 | 638 | 658 |
| Application | 441 | 0 | 0 | 378 | 423 |
| Api | 270 | 0 | 0 | 270 | 270 |
| Client | 319 | 0 | 0 | 306 | 308 |
| Desktop | 562 | 0 | 2 | 548 | 553 |
| **Total** | **2253** | **0** | **2** | **2140** | **2212** |

No hang. Domain `Floor.ChairHistoryDomainTests` (3) was written after the code, not red first. Not run / not covered: Android device and desktop screenshots, performance, backfills with real data (Phase 37-40), multi-terminal Wi-Fi, printers, installers, APK. NOT VERIFIED.
Both earlier flaky tests passed in this run (made deterministic, see Task 9).

## Phase 5 (merged tables and cross-table orders, in progress, 2026-12-02)

### Tests added
| Task / issue | Tests (project) | Red first because |
|---|---|---|
| T1 FLR-014/015 base | `Floor.TableGroupTests` 19 cases (Domain): open, join, quiet repeat, refusals by table state (6), primary that cannot lead (3), primary of another group, member of another group, reservation override, closed group, remove with/without chairs, close frees companions; `Floor.TableGroupPersistenceTests` 4 (Application): concurrent join of one table into two groups (one wins), unique open membership at SQL level, group keeps its shared order, backfill of old merges incl. unresolved list | Domain: compile errors (TableGroup, error codes did not exist). Application file: project did not compile before; no separate RED run (see evidence/p05-task1-tests.txt) |
| T2 FLR-015/021, MT6 | `Floor.TableGroupCommandTests` 21 cases (Application; 15 are the MT6 list as one Theory), `TableGroupApiTests` 2 (Api) | compile errors (command types did not exist); the first run had one failing assertion of mine (tuple holding arrays), fixed in the test, no product change |
| T3 FLR-005, MT1/2/4 | `Floor.JoinedTableOrderTests` 11 (Application), `TableGroupApiTests.JoinedTables_PrimaryOrder_...` 1 (Api), `WaiterScreensTests.JoinedTables` 3 (Client), `JoinedTableChairsTests` 2 (Desktop) | Client and Desktop: seen failing first (`Companions` did not exist; chips said C1 instead of T01-C1). Application and Api: they did not compile before (ChairRef, ChairRefs, ChairLabels); no separate RED run |
| T4 MT1/MT5, FLR-006/016 | `Floor.JoinedTableSettlementTests` 6 (Application: KOT lines carry the serving table, serving table outside the group refused, settle then depart frees both tables and ends the group, cancel does the same, cleaning required ends the group only when every table is clean, moving a grouped order is refused then allowed after the joined chairs are released), `EscPosRendererTests.Kot_GroupsTheDishesByTheTableTheyAreServedAt` (Desktop), `KitchenDisplayViewModelTests.ATicketLine_OfJoinedTables_NamesTheTableTheDishIsServedAt` (Desktop), `WaiterScreensTests.TicketCard_JoinedTables_...` (Client) | compile errors for the Application file (`ServingTableId` did not exist) and for the Desktop renderer test (`KotLine.ServingTableCode`); the settle/cancel/depart rows passed once it compiled, so they pin behaviour rather than fix it |
| T5 FLR-007, MT7, BD-27 | `Orders.ConsolidationTests` 8 (Application: preview lists lines, tickets and warnings and changes nothing; a blocked preview says why; preview matches the commit result; the original order and KOT numbers stay, no stock movement; refused after a payment; refused for a waiter who does not own all sources but a manager may; stale version and missing reason; the old merge route is a wrapper), `ConsolidationApiTests` 2 (Api), `WaiterScreensTests.JoinedTables` Details_CombineOrders x3 (Client), `CombineOrdersTests` 3 (Desktop) | Client: the combine button did not exist (2 failed at run time); Desktop: compile errors (`ConsolidateAsync`, `CombineCommand`); Application and Api: types did not exist, no separate RED run |
| T6 MT3, MT8 | `Floor.JoinedTableFloorTests` 4 (Application: the map keeps two tables linked by a group with the shared order, the details show the same link and hide the order from another waiter, the floor summary counts the order once, unmerge with seated guests is refused by both routes), `WaiterScreensTests.TableCard_JoinedTable_ShowsTheLinkBadge_...` (Client), `JoinedTableChairsTests.Tile_OfJoinedTables_CarriesTheLinkBadge_OnEveryMember` (Desktop) | compile errors (`TableGroupId`, `JoinBadgeText`, `JoinBadge` did not exist); the Application file was run only after the fields existed (no separate RED) |
| T7 FLR-009, STK-011, BD-28 | `Orders.EqualShareTests` 5 (Application: the equal split of an order is refused and changes nothing; the other split modes still work; the backfill marks only old share lines and can run twice; share lines are not restocked on cancel but real dishes are; share lines are left out of the item sales report) | compile errors (`ShareLineBackfill`, `ErrorCodes.UseBillSplit`, `OrderItem.IsShareLine` did not exist) |

### Existing tests changed in Phase 5 (assertion follows the intended new behaviour; list for review)
- T7, Api `TableChairOrderAcceptanceTests.Acceptance_SplitOrder_ByChairAndEqualShare_PreservesExactTotal`: the by-chair half is unchanged; the equal-share half used to expect 200 and three bills that add up, now expects 400 `USE_BILL_SPLIT` and that the order keeps its subtotal (the order split is no longer equal, BD-28); the cleanup no longer lists share children.
- T3, Api `SeatGroupProductionApiTests.Unmerge_KeepsTheOrderAndItsHistory_ButNotWhenGuestsWouldNotFit`: a party of six on two joined tables of four now holds chairs on both, so the test releases the guests on the companion chairs (`POST api/orders/{id}/chairs/change`, reason Left) before the unmerge that used to succeed right after the guest count was lowered, and first asserts the unmerge is refused while they sit. Every other assertion (order, tickets, items untouched, guest-count refusal) is unchanged.

## Phase 5 gate (end of Task 8, 2026-12-02)
Build `dotnet build HotelPOS.sln`: **0 errors**, 2 warnings (the second, incremental run; the first run, kept as `p05-build-first-run-BG1002.log`, stopped on the known WPF design-time glitch BG1002 and was repeated after deleting `src/HotelPOS.Desktop/obj/Debug`). Each project run once, one after the other, `evidence/p05-*`:

| Project | Passed | Failed | Skipped | Phase 4 gate |
|---|---|---|---|---|
| Domain | 680 | 0 | 0 | 661 |
| Application | 500 | 0 | 0 | 441 |
| Api | 275 | 0 | 0 | 270 |
| Client | 327 | 0 | 0 | 319 |
| Desktop | 570 | 0 | 2 | 562 |
| **Total** | **2352** | **0** | **2** | **2253** |

No hang. Existing tests changed in Phase 5: 2 (listed above). The authorization matrix gained 2 lines (read and accepted). One unrelated hub-timing test (`SecurityApiTests.DeactivatingDevice_...`) failed once in a whole-Api run during Task 7 and passed alone and in the gate run.
Not run / not covered: Android device and desktop screenshots, performance, backfills with real data (Phase 41), multi-terminal Wi-Fi, printers, installers, APK. NOT VERIFIED.

## Phase 6 (orders, drafts, supplemental ordering, 2026-12-02)

### Tests added
| Area | Tests (project) | Red first? |
|---|---|---|
| Task 3 server (ORD-009/010) | Application: idempotent submit, retry of a lost append race, `AppendConflictDto` tests | Seen red at runtime before the code (the retry-race test failed with a real lost race). `Submit_WithoutAKey_StillWorks` and `ConflictRetry_DoesNotRunAnUnkeyedCommandAgain...` pass before and after on purpose |
| Task 4 server (ORD-008, SEC-004, AO3) | Application `AppendRulesTests` 14, 9 in `BillingTests`; Domain `SupplementalOrderTests`, `ChairResumeTests` (+13); Api `OrderAppendRulesApiTests` 4 | 11 Application tests red before the handlers; Domain tests compile-red then passing; Api append test shown red by a temporary change to the middleware list; **`Supplemental_NeedsAKey_...` never seen red** |
| Task 7 (AO4) | Application concurrency and ownership matrix | All green on first run (behaviour came from Tasks 3/4); the two concurrency tests were shown red by switching the retry off; **`AppendAndCancelAtOnce...` and `AppendAndRequestBillAtOnce...` never seen red**, timing based, may not collide on every run |
| Tasks 1, 2 (drafts) | Client `DraftIdentityTests` 12, `WaiterDraftIdentityScreensTests` 7, `WaiterStaleDraftScreensTests` 6; Desktop `LocalDraftIdentityTests` 9, `OrderBuilderViewModelTests` identity 6 + stale 5; Application `OccupancyStampTests` 2 | Store and stale tests: compile-red only. **Android builder page tests of Task 1 (`WaiterDraftIdentityScreensTests`) written after the code**; sensitivity checked by one mutation, the rest not mutation-checked |
| Task 3 clients (RT-002, DRF-006) | Client `WaiterPendingDraftScreensTests` 9; Desktop pending 7, `DraftListViewModelTests` 6 | Android: 9 seen red at runtime against the Task 2 source; desktop: compile-red only |
| Task 5 (DRF-003, ORD-003) | Client `WaiterHeldOrderScreensTests` 6; Desktop held 3 | Android: 6 seen red against the Task 3 source (implementation reverted for the check); **Desktop `HeldOrderTests` pin behaviour that already existed, never red** |
| Merge step and Task 6 (ORD-008/009/010, AO1, AO2) | Client and Desktop tests of refusals, Review & resend, withdraw, supplemental, keyed submit and the "Already ordered" workspace (see 64185af, 1b8ac13); Application `ThreeAppends_ProduceKot001_002_003_AndOneOutstandingBill` | Not recorded as seen red by the previous agent; treat as written with or after the code |

### Existing tests changed in Phase 6 (assertion follows the intended new behaviour; list for review)
- Application `BillingTests.RequestBill_SnapshotsTheLines_LocksTheOrder_AndTellsTheCounter` and `OrderTests.Append_CreatesTheNextBatch_ButNotOnceABillWasRequested`: one assertion each, `ORDER_LOCKED` -> `WITHDRAW_BILL_FIRST` (AO3, on purpose).
- Application `Support/TestDoubles.cs` (`TestCurrentUser`): per-flow user (`UseUserInThisFlow`), nothing changes for other tests.
- Api `authorization-matrix.txt`: +2 intended lines (`withdraw-bill`, `supplemental`).
- Client `DraftAndDeviceTests` (3: keyed `DraftKey` instead of a table number), `WaiterScreensTests` (4 tests read the stored draft through the keyed slot; the unconfirmed-send slot test compares key, request and lines instead of raw JSON because migration rewrites the seeded legacy record; two `NotContain(StartsWith("hotelpos.draft."))` widened to `"hotelpos.draft"`; `MyOrders_HeldTab_ShowsDrafts_AndResumeOpensTableOrder` expects `tables/8/order/8/add`, was `tables/8`).
- Desktop `OrderBuilderTests` (`Exists(5)` -> `HasDraftForTable`, `Load(5)` -> keyed, the guarded-slot test uses a takeaway key) and `OrderBuilderPortionTests` (two seeded drafts got a `Key`).
- Merge step (`64185af`): Client `WaiterScreensTests` theory rows for a BillRequested and a Paid order now expect the actions `withdraw-bill` and `add-supplemental` (were "": the intended new actions); Desktop `HeldOrderTests` (4 mock lines) and `PendingDraftTests` (1) follow the new `IOrdersApi.SubmitAsync(id, key, ct)` signature, same assertions.
- No assertion was deleted or weakened. Two merged-tree Client tests failed in the first run and were fixed in production code (`38fa9c6`), not in the tests: `WebTokenContractTests.RazorFiles_UseTokensNotHexLiterals`, `WaiterScreensTests.Details_OpenedByOrderId_ReadsTheOrderFirst_ThenItsTable_AndGoesBackToMyOrders`.

## Phase 6 gate (2026-12-02): build + affected tests only
**The full five-project suite was NOT run, by owner decision.** Build `dotnet build HotelPOS.sln` on the merged tree: 0 errors, 2 warnings (`evidence/p06-build.log`).

| Project | Passed | Failed | Skipped | Phase 5 gate | Where seen |
|---|---|---|---|---|---|
| Domain | 693 | 0 | 0 | 680 | Track A branch (`p06a-test-Domain.log`) |
| Application | 523 | 0 | 0 | 500 | Track A branch (`p06a-test-Application.log`); merged tree filtered sanity 44 passed (`p06-test-Application-filtered.log`) |
| Api | 279 | 0 | 0 | 275 | Track A branch (`p06a-test-Api.log`) |
| Client | 376 | 0 | 0 | 327 | merged tree, full run (`p06-test-Client.log`); first run 374 passed, 2 failed (`p06-test-Client-first-run-2-failed.log`) |
| Desktop | 617 | 0 | 2 | 570 | merged tree, full run (`p06-test-Desktop.log`), 2 m 17 s, no hang |

Not run / not covered: Domain, Application (full) and Api on the merged tree in one run (the merge changed no server file); Android device and desktop screenshots; backfills with real data; real old drafts; multi-terminal Wi-Fi; printers; installers; APK. NOT VERIFIED.

## Phases 7-11 (2026-12-03): NO TESTS WRITTEN OR RUN
Code-only mode. The whole solution (five test projects included) builds, which proves only that the existing tests compile. Phases 7-11 add no tests and no existing test was run against the new code; every behaviour is UNTESTED. Test debt for Phases 19-20: bUnit home/continue/frequent (P7); Application ownership filter and frequent query; KOT amend/recall/handover/pickup policy/print claim rules (P8); combine, no-kitchen orders, receipt status (P9); the Phase 10 gate tests (6400 worked example, refund in a later shift, refund after day-end, payment during close), reversal, split by quantity, line discount, IGST print, Z snapshot, adjustments; stock reserve/cancel disposition/import reset/undo/export/StockChanged (P11); migration `Phase43_Phases7to11` on an empty and on a populated database (backfill SQL runs only on real rows).

### Existing tests expected to break (copied from the notes; none touched or run)
**Phase 7**
- Client: `HomePage` bUnit tests that count sections/headings (new sections, one extra GET `api/waiter/home`; the page falls back to the old sections on failure). `FavouritesStore.Search` ordering test only if it has an exact-code/prefix case that expects menu order.
- Desktop: `DashboardViewModelTests` / `DashboardPanelTests` (unmocked `GetWaiterHomeAsync` returns a default; handled); `ScreenRenderingTests` for the dashboard XAML (new bindings MyGroups, ReadyTickets, WaiterHomeSummary, ContinueGroupCommand, ConfirmTicketPickupCommand).
- Api: `AuthorizationMatrixTests` (matrix edited by hand).

**Phase 8**
- Api: `AuthorizationMatrixTests`; tests where a non-owning waiter, Cashier or Admin calls `/serve` (now 403; `Support/ApiScenario.cs` helpers use the owning waiter); `KitchenApiTests` / `KitchenMonitoringAndPickupApiTests` recall cases (policy `kitchen.recall`, Waiter never had it); Print tests checking the copy label of a second copy after an unreported first copy; seed/role tests that count permissions or settings.
- Application: `ServeOrderCommand` tests run as a user without Waiter/Manager role; `KitchenSync` / `TicketFactory` tests that construct tickets (header snapshot needs Users and chairs lookups); `RecallKitchenTicketCommand(int)` kept as a constructor.
- Desktop: `PrintQueueTests` for `KotAutoPrinter` (`PrintAsync` now called with `autoPrint: true`, catch-up starts when an `IPrintApi` is supplied); `KitchenDisplayViewModelTests` invoking `RecallCommand` (needs an `IDialogService`); `TableDetailsViewModelTests` for `CanCancel` on Preparing/Ready lines and `ShowServe`; `ScreenRenderingTests` (`KitchenDisplayView.xaml`, `TableDetailsView.xaml`).
- Client (bUnit): `KitchenBoardTests` / `KitchenRulesTests` expecting Recall for every kitchen user and exact card text; `WaiterScreensTests` (Serve only for Waiter/Manager, new Change button); notification tests counting `NotificationKind` values.

**Phase 9**
- Desktop: `CashierWorkspaceViewModelTests` (8 chips, `QueueFilter` extended, `Rebuild`, optional `ICashierWorkspaceApi`/`IDialogService` from the provider); `ScreenRenderingTests` for `CashierWorkspaceView.xaml` and `Cashier.xaml` templates (new bindings `ReceiptNotPrinted`, `CanMark`, `IsMarked`, `Rows`); any test asserting "This bill was changed on another counter" (now "Bill changed - review the new total ..."); `BillingViewModelTests` building `BillDetailViewModel` (new optional last argument) and tests building `DocumentPrinter` positionally (new optional last argument) compile unchanged.
- Api: `AuthorizationMatrixTests` (3 lines); seed/menu tests comparing the full `MenuItemDto`/create request shape; `OrderFlow` tests creating orders of no-kitchen items.
- Application: `CreateOrder` / `CreateSupplementalOrder` / `TicketFactory` tests that count tickets; bill DTO snapshot tests (`PaymentDto.ReceiptPrintStatus`). Client bUnit: none expected.

**Phase 10**
- Any test that takes a UPI/card/wallet payment or a refund without first opening a shift now gets `SHIFT_REQUIRED` (Application `BillingTests`, `Cash/*`, `Gst/*`, `Reports/*` helpers; Api `PrePaymentBillingAndIdempotencyApiTests`, `ReconciliationApiTests`, `ShiftReconciliationApiTests`, `CashApiTests`). Cash tests with another cashier's shift open on the same device now get `SHIFT_BELONGS_TO_OTHER_CASHIER`.
- `ReportTests.DailySales_SplitsBillsByBusinessDay_AndNetsRefunds` (refunds on the refund day); `DayEndTests` expecting `DAY_CLOSED` for a refund after day-end.
- Tests applying a predefined discount above the cashier cap without approval; `ReopenBill` of a Finalized bill without a reason (`BillingTests` near line 339).
- `ShiftTests` reading a closed shift's figures after later refunds (now frozen) or reconciling UPI/card only through the two old fields (extra rows appear).
- `PaymentMethodTests` / API tests asserting the exact `PaymentMethodDto` JSON (gains `verification`). `BillTests` period-key test still passes (new parameter optional). No test double of `IAppDbContext` / `IShiftLocks` found.
- Tests that apply migrations and run the model through EF failed before the migration existed; `Phase43_Phases7to11` now exists but is unrun.

**Phase 11**
- Application Import tests: NEW dishes with blank Tax and no default tax (now refused); undo tests expecting ledger rows deleted / count restored to the pre-import snapshot; re-import tests expecting stock columns to overwrite live counts; tests calling `ImportExecutor.ApplyMenuAsync(batch, rows, ct)` or building `ImportPlan<T>` / `ImportFileRequest` positionally (trailing optional members, only reflection-style use breaks); a test comparing template headers to the old literal list.
- Application `StockRulesTests`: cancel of a Preparing line asserting a restock (STK-002 now writes off), cancel of a Ready order restocking, tests relying on `IsAvailable` being rewritten from the count on waste/correction (STK-004).
- Api `StockRaceApiTests` / `StockAcceptanceApiTests`: error text and `Data` of a refused send (all shortages listed, "has just run out"); the first-shortage-only message test. Api authorization matrix (line for `api/import/menu-export`); any test asserting the full `HubEvents` list.
- Desktop: `KitchenStockViewModel` movement-filter count (one more kind); `ScreenRenderingTests` import wizard snapshot (new buttons/checkbox). Client: Stock page markup tests (new `stock-switch` button).

## Phases 16, 17, 18 (2026-12-03): NO TESTS WRITTEN OR RUN
Code-only mode. The whole solution (test projects included) builds with 0 errors after each of the three merges, which proves only that existing tests compile. Test debt for Phases 19-20: P16 finalize gap-free proof (property/concurrency), deferred-assignment Application tests (finalize + settle in one command, free bill with GrandTotal 0, finalize then failing step), Server-Timing/slow-query, warm-up, Desktop virtualization render, Android memoization; P17 `SequenceGapDetector`, `RefreshCoordinator` single-flight/trailing, notifier ordering/SyncMark/Resync, station join at connect, orphan key release, restored pending key; P18 invoice-day recognition, GST by invoice date, outstanding, day-end bridge, cash adjustments in P&L, reversals in payments report, print queue lanes/breaker, uncertain print, drawer, failure tracker, KOT reprint reason; report-totals-reconcile property test.

### Existing tests expected to break (copied from the notes; none touched or run)
**Phase 16**
- Desktop OrderBuilder view-model tests asserting `Items` tile identity/count right after a menu change or counting `CollectionChanged` events (now one Reset per refill, no category rebuild when unchanged).
- ScreenRendering tests of the order builder (menu grid virtualized: a small host window builds only visible tiles).
- Client.Tests (bUnit) of `OrderBuilderPage`/`MenuItemCard`: `ShouldRender` skips repaints when item/image/pin unchanged; a test counting more than 60 `menu-item` cards in a category.
- Client/Api tests of `WaiterApi.GetMenuAsync` expecting `api/menu` (no query) after `InvalidateMenu()`: now `api/menu?version=N` once a menu was held.
- Api/Application tests asserting audit `BillFinalized/BillSettled/PaymentReceived` content/order or reading `InvoiceNumber` from the audit JSON (meant to be identical); a test calling `FinalizeWithoutNumber` must call `AssignInvoiceNumber`.
- Model-snapshot / pending-migration check (resolved by `Phase47_PerfRealtimeReports`).
**Phase 17**
- Desktop `TableMapViewModelTests` that raise a hub event and immediately assert a reload / call count (coalesced, starts 250 ms later).
- Desktop tests constructing `ReconnectCoordinator` now own a 15 s `Timer`; an `ISafetyPolled` page in a long wait sees extra refreshes.
- Client (bUnit) tests firing a realtime event on Tables/Home/MyOrders/Kitchen/Stock/TableDetails/OrderBuilder/Completed and asserting a load within a few ms (250 ms coalescing); fakes calling `Reconnected` still work (handlers awaited concurrently).
- Any test counting `WebRealtimeClient` reconnect handler order (now concurrent).
- Api tests with a fake hub asserting exact messages: each publish now also sends a `SyncMark` to `Clients.All`.
**Phase 18**
- Application/Api: sales, dashboard and GST tests that finalize a bill but do not pay it and expect it absent (now present); `GstReportTests` invoice month vs settle month and the "pending bills" warning text; day-end tests comparing `DayEndSummaryDto` JSON (new fields); `ReportTests` for floor-performance orders count, waiter AOV (`WaiterAov`), cancellations `TableCode` for takeaway, payments report refund columns when a reversal exists; P&L tests that compare totals when a shift variance exists; invoice-number tests where the invoice is issued between midnight and 04:00 (month now follows the business day).
- Api: `AuthorizationMatrixTests` (3 lines added: outstanding, print failures, print drawer); Print tests asserting the KOT copy label "DUPLICATE" (now "REPRINT - NOT A NEW ORDER"); tests constructing `ReserveCopyRequest` positionally; anything snapshotting `PrintLogDto`/`ReceiptDocument` JSON.
- Desktop: `PrintQueueTests` (one lane per printer; breaker opens after 3 failed jobs on a printer, later jobs fail fast); `PrintLogViewModelTests` (an unconfirmed Reserved copy older than 2 min is Failed-like); `StatusBarViewModel` tests (`FailedPrintCount` adds server-only failures when a tracker is supplied); `PrintKotButtonTests` / `CompletedOrdersViewModelTests` if they supply an `IDialogService` (reason prompt); `CashViewModelTests` (new optional ctor arg); `DayEndViewModel` totals label "Bills settled" is now "Bills invoiced"; `ScreenRenderingTests` (new bindings on ShellView, PrinterSettingsView, ShiftBarView).
- Tests that apply migrations then query the model (resolved by `Phase47_PerfRealtimeReports`).

## Phases 12, 13, 14, 15 (2026-12-03): NO TESTS WRITTEN OR RUN
Code-only mode. The whole solution (test projects included) builds with 0 errors after the merges, which proves only that existing tests compile. No render, screenshot, emulator or device check was done; XAML and Razor are compile-checked only.
Test debt for Phases 19-20:
- **P12 auth tests to ADD:** device secret flows (enrol on first sign-in, id+secret login, enrolled terminal by name refused `DEVICE_NOT_ENROLLED`, disabled device 403 `DEVICE_DISABLED`, wrong secret `DEVICE_SECRET_INVALID`, enforced mode without terminal, loopback administrator exception, admin reset revokes refresh tokens and closes hub connections, two concurrent first sign-ins); approval-token binding (requester, terminal, entity A vs B rejected without being spent, anonymous call 401, approval-failure counter pauses approvals only, login lockout unaffected); claim refresh within 30 s and at once after role/permission change and user deactivation; hub group move on role-permission change; capabilities for 5 roles x fixture order and bill (and waiter ownership); a `NoRoleBasedAuthorizeAttributes` reflection test over every controller; Admin without bypass (seeded rows only; DB restored without a seeder run); seeder grants the eight new permissions to the right default roles once; `authorization-matrix.txt` regenerated.
- **P13:** `StatusStates` (every enum member resolves, reverse map has no collisions), `WebTokenContractTests` extended (new keys in XAML and CSS, soft/text pairs), ThemeService swaps Tokens.Light/Dark without touching Tokens.xaml, StatusChip bUnit (state class, icon + label, solid Ready), WPF StatusChip colour per state in both themes.
- **P14:** `MinSizeScrollViewer.ContentSizeFor`, `ShellViewModel.IsCompactFor`, group folding persistence, `DataPage.IsEmptyShown`, `CompletedTicketRow` numeric keys, DataGrid convention test (money columns have `SortMemberPath` + number styles), `PageStateConventionsTests`, reversal / line-discount / reconciliation commands, capabilities gating.
- **P15:** CSS contract test for `responsive.css` (no `:has(`, token-only colours, the three breakpoints); `ViewportState`; `ShellState` back stack; approval sheet flow; capability-driven line buttons; menu admin import.

### Existing tests expected to break (copied from the notes; none touched or run)
**Phase 12**
- `HotelPOS.Api.Tests/SecurityApiTests.cs` (about lines 173-231 and 581): call `POST /api/auth/approval` anonymously and expect 200/409; it is now 401 without a token. Also its lockout expectations: wrong approval passwords no longer lock the approver's login (they pause approvals; code ACCOUNT_LOCKED on the approval call only).
- `HotelPOS.Application.Tests/Auth/AuthTests.cs` and `Billing/BillingTests.cs`: any test that expects `LoginFailures`/lockout from a wrong approval password, or that builds `ApprovalTokens` entries without requester (still works) - check the lockout ones.
- Any test (Api or Application) that logs in repeatedly with a DeviceName AND passes `EnrolDevice=true` or a device secret - none exists; tests send neither, so they keep working in transition mode.
- `HotelPOS.Api.Tests/AuthorizationMatrixTests` snapshot: new lines appended (4); if the test generates a different order the snapshot needs a re-sort only.
- Hub tests that assert audience by role names (`AuthAndPipelineTests`, `HubTests`, `Application.Tests/Support/TestDoubles.cs` recorders, `BillingTests`, `DayEndReminderTests`, `PrintLogTests`): they may assert `audience.Roles`; audiences are now in `audience.Permissions`.
- Tests that mint an Admin token with only the Admin role claim and no `perm` claims (none found by grep, but the Admin role bypass is gone): such a token now gets the user's DB permissions per request, so it works for seeded Admin users.
- `Desktop.Tests` that construct `LoginViewModel` directly (none found) need the new `ISecureStore` argument; tests of `ModuleRegistry.ForUser` that pass only roles=Admin and no permissions now expect no admin modules.
- Existing role-seeding tests that assert Admin's `RolePermissions` count equals `Permissions.All` minus `NotForAdmin` - count is now 8 higher by design (still matches the formula).
**Phase 13**
- `WebTokenContractTests`: still passes as far as read (first `}` of each block is not inside a comment; I removed `{}` from comments for that reason). Extend it: new keys exist in both XAML and CSS, soft/text pairs, pairwise distance of the 12 accents (will fail for Available/Ready by ruling 2), hex-free Razor still holds.
- `ThemeTokenContractTests.LightAndDarkTokens_DefineTheSameKeys`: still holds (same keys added to both files). Add the new soft/text pairs to `ContrastPairs`.
- `PrimitivesTests` (Client, StatusBadge): StatusBadge now renders a nested `StatusChip`; class names and `data-testid="status-badge"` are unchanged, so it should pass; an exact-markup assertion would fail.
- `StatusPresentationTests`: icons for PartiallyPaid (`pie`) and Cleaning (`sparkles`) changed; `Icon.Paths` parity assertions pass (icons added). Add tests for `StatusStates` (every enum member resolves, reverse map has no collisions).
- Desktop render/UI tests that look for `StatusBadgeColumn` columns on Dashboard/ActiveOrders/TableMap (find by type): `StatusChipColumn` is a different type.
- Desktop tests calling `TransitioningContentControl.AnimationsAllowed`: unchanged value.
- New tests wanted: ThemeService swaps Tokens.Light/Dark without touching Tokens.xaml; StatusChip bUnit (state class, icon + label, solid Ready); WPF StatusChip colour per state in both themes.
**Phase 14**
- `NavigationGroupTests`: admin/manager navigation lists (the Stations module is hidden; "Kitchen stations" no longer a sidebar row); `IsNarrowWindow` / `SearchWidthFor` still exist and still pass (unchanged), but the narrow rule no longer drives the sidebar.
- `ShellViewModelTests`, `ShellView` render tests: sidebar width 232/68, `ApplyWindowWidth` now sets `IsSidebarCollapsed` below 1280 DIP (was always false); `ToggleSidebar` now pins a preference; the top bar no longer has the clock, theme, help buttons (overflow menu), the sidebar no longer has `DeviceStatusCard` (AutomationId `DeviceStatusCard` gone), the status bar no longer has the connection dot/text/terminal/version, the `ShiftBarView` is no longer in the shell (new AutomationIds `ShiftChip`, `BusinessDateChip`, `TopBarOverflow`, `SidebarToggle`, `BannerStrip`, `PageHost`, `TerminalName`).
- `LiveFlowScreenshots` (sets `IsSidebarCollapsed` directly, still compiles).
- `ScreenRenderingTests`: every changed XAML (shell, Cashier.xaml, CashierWorkspaceView, DashboardView, DevicesView, PrinterSettingsView, ShiftCountPanelView, TableDetailsView, 18 grid views now wrapped in `DataPage`, numeric columns).
- `CashierWorkspaceViewModelTests` / `BillingViewModelTests`: `BillLineRow` and `AmountRow` got trailing optional parameters (positional construction still compiles); `IBillingApi` has three new members (NSubstitute fakes fine, hand-written fakes must add them); `BillDetailViewModel` now calls `GetCapabilitiesAsync` on every new bill (an unmocked call returns null and is ignored).
- `PrinterSettingsViewModel` tests: constructor gained optional `IMenuApi`; `OnNavigatedToAsync` is now async.
- `DashboardViewModelTests`: constructor gained optional `ILocalDraftStore`.
- `OrderBuilderViewModelTests`: `OrderBuilderContext` gained `QuickBill`; a Frequent category chip appears when `GetFrequentItemsAsync` returns rows (a substitute returning null: none).
- `MenuTests` / Api menu JSON snapshot tests: `MenuEntryDto.RequiresPreparation`.
- `ShiftBarViewModelTests`: new `ChipText` / `BusinessDayText`.
- New tests wanted: `MinSizeScrollViewer.ContentSizeFor`, `ShellViewModel.IsCompactFor`, group folding persistence, `DataPage.IsEmptyShown`, `CompletedTicketRow` numeric keys, DataGrid convention test (money columns have `SortMemberPath` + number styles), `PageStateConventionsTests`, reversal/line-discount/reconciliation commands, capabilities gating.
**Phase 15**
- `ShellTests` / `AccessibilityFollowUpTests` (bottom nav selectors `nav.bottomnav > *`, `a`): markup unchanged, should pass; the More sheet role line now joins all roles (`MainLayout`): any test asserting the first role only still passes for single-role users.
- bUnit pages that render `BottomSheet` / `DetailPane` / `MainLayout`: new injected `IServiceProvider` (always available in bUnit) and optional `ViewportState`/`ShellState`; `MainLayout` calls `IJSRuntime` once after first render (loose JSInterop returns 0, strict mode throws inside a try/catch in `ViewportState` - OK).
- `OrderBuilderPage` tests: the review sheet content is now rendered through `ReviewBody`; the DOM inside `.sheet` is the same, but the page has two classless wrapper divs around the menu. Tests that count direct children of the page root or assert `.cart-bar` as a sibling of `.items` may fail.
- `TableDetailsPage` tests: `cancel` flows now take the `RunWithApprovalAsync` path (same toasts); a test that cancels a Preparing line as a waiter now sees the approval sheet instead of an error toast; capability-driven visibility of Cancel line / Change / Withdraw / Supplemental / Departed when `GetOrderCapabilitiesAsync` is stubbed.
- `ConnectionPill` tests that assert the exact title text (`Real-time connection`) - now `Real-time connection: <state>`.
- `WebPolishTests` (reads `app.css`, `kitchen.css`): untouched files; `WebTokenContractTests` untouched files (`tokens.css` not edited); the Razor hex rule holds (no `#rrggbb` in any new Razor file; checked by reading).
- A new CSS contract test should cover `responsive.css` (no `:has(`, token-only colours, the three breakpoints).
- Android MAUI build is part of the solution; nothing in tests references `MainActivity`.


## Code-completion wave (2026-12-03): NO TESTS WRITTEN OR RUN
Code-only mode. Each worktree built the solution with 0 errors (existing tests compile only); the merged result was not rebuilt by the docs step. Nothing was rendered, run on a device or applied to a database (`Phase49_CodeGaps` never applied). Test debt for Phases 19-20 on top of the earlier sections:
- **To ADD (server):** payment verification (Gateway payment Pending, not in paid amount/shift/report; verify true/false; settle/void/reopen fail the pending rows), payment plan (Equal with extra paise, ByAmount, covers-balance flag), item discount approver column, GSTR-1 seller snapshot + `SELLER_GSTIN_CHANGED`, day-end exceptions, combine of split orders (all Open/unpaid/unheld, at least two orders, one transaction rollback text), import `StockChanged`, stock overview with a switched-off dish, `Category.ParentId` (create/update null/0), export extra columns, weight-based `OrderStock` rounding, per-station reminder, kitchen DTO fields, `GET api/kitchen/monitoring`.
- **To ADD (fix):** amend Waste on unstarted Cancel and QtyReduce (count unchanged, `Waste` ledger row), Restock on started (no restore), GET amendments (200 ordered, 404 unknown ticket, waiter allowed).
- **To ADD (secperf):** `StaffScope` mapping per role and custom role, approval without Admin shortcut, `DEVICE_NOT_ENROLLED` for a token without `device_id` when enforced (and the exemptions), `TryEnrolAsync` race (real relational provider), hub `X-Device-Secret` mismatch, settings snapshot invalidation on `Setting` save, `GetMyTables` unbilled amount, `GetTableMap` without duplicate rows, `SafetyPoller` tick rule, builder auto key lookup.
- **To ADD (clients):** Android `ShellModes.ForRoute` / `MayOpen`, `BackLayer`, `IMenuCacheStore`, `MenuItemForm`, recall approval flow, amend Restock/Waste; Desktop Outstanding screen, day-end exceptions/bridge, tolerant decimal parsing, high-contrast theme swap.

### Existing tests expected to break (copied from the notes; none touched or run)
**Server business (`pcg-server-notes.md`)**
- Application: `BillingTests` that count `Payments` with `Status` of a Gateway method (none exist today); tests that construct `PortionSpec`/`StationDto`/`MenuCategoryDto` positionally (new trailing optional members, still compile); `DayEndTests`/`GstTests` that compare full DTOs (new `Exceptions` list, new warnings); combine tests expecting refusal for split orders or "bills stay withdrawn" text.
- Api: authorization matrix gets three lines (verify, payment-plan, kitchen/monitoring); JSON snapshot tests of `PaymentDto`, `BillItemDto`, `CategoryDto`, `MenuItemPortionDto`, `KitchenTicketDto`, `StationDto`; model/migration tests until the migration is applied (`has-pending-model-changes` is clean).
- Stock: `OrderStock` tests with portions whose `StockUnitsPerPortion` != 1 (default 1 keeps old behaviour); `GetStockOverview` row counts when a dish is switched off without a count.
- Menu export tests that compare the CSV header row (two extra trailing columns).

**Fix (`pcg-fix-notes.md`)**
- `AuthorizationMatrixTests`: snapshot already updated with the new GET line.
- Any route-count / OpenAPI snapshot may need a refresh.
- Existing amend tests should not change (null = old behaviour).

**Security, perf, realtime (`pcg-secperf-notes.md`)**
- Any test that builds a custom role or token with only a role claim and expects a handler-internal rule by role name (Application: `OrderTests`/`BillingTests` waiter-vs-cashier ownership, `PickupPolicy`, print-failure visibility, approval tests that approve as Admin without the permission row) - the doubles' `ICurrentUser.HasPermission` must now return the real permission set; a double whose `HasPermission` is "true for Admin only by role" fails.
- Tests asserting `ApprovalRules.MayApproveAsync` returns true for an Admin user with no seeded `RolePermissions` rows.
- `DeviceLoginGate` / `RegisterDevice` tests that use a mocked `IAppDbContext` without a relational provider: `ExecuteUpdateAsync` needs a real provider (the in-memory provider throws).
- Hub tests that connect with an enrolled device and an arbitrary `X-Device-Secret`.
- Desktop `DashboardViewModel`, `ShiftBarViewModel`, `ExpensesViewModel`, `BillDetailViewModel`, `CashierWorkspaceViewModel` tests that give the session roles only (no permissions): the visible panels/buttons now follow permissions. `KitchenDisplayViewModel` tests that count reloads while the fake realtime is Disconnected. `RealtimeClient` ctor gained an optional argument (source compatible).
- Application tests that count settings queries or change a setting through a second context in the same scope and read it again.

**Desktop UI (`pcg-desktop-notes.md`)**
- `ScreenRenderingTests` (every changed XAML: Devices, Backup, Roles, Sections, Categories, Taxes, Stations, Completed orders, Day-end, Outstanding (new, must be added to the screen list), cashier workspace, Table map, KDS, order builder, theme dictionaries incl. new `Tokens.HighContrast.xaml`).
- View-model tests: `CashierWorkspaceViewModel` (new tabs/destinations, constructor if dependencies changed), `DayEndViewModel` (exceptions/adjustments/bridge lines, tolerant decimal parsing), `DayEndHistoryViewModel`, `ShiftsViewModel`, `CompletedOrdersViewModel` (new `IKitchenApi` call and constructor), `KitchenDisplayViewModel`, `OrderBuilderViewModel` (no-kitchen badge), `TableTileViewModel`, `NotificationRouter`, `BillDetailViewModel`, `ShiftCountPanelViewModel`, `DashboardViewModel`, `ThemeService`.
- Any test that mocks `IKitchenApi` with a strict fake now needs `GetAmendmentsAsync`.
- Tests that reference `ShiftBarView` or `DeviceStatusCard` (deleted).
- `PrimitivesTests` / StatusChip lookups for table tiles and the device live pill.

**Android + shared client UI (`pcg-android-notes.md`)**
- `WebPolishTests` / CSS contract tests that read `app.css` / `waiter.css` for exact `.conn.*`, `.table-card.st-*`, `.floor-tile.st-*` declarations (now `--st-*` tokens, `st-preparing` and `st-billing` split into two rules); `WebTokenContractTests` if it pins the dark `--st-completed` / `--st-offline` values.
- bUnit `KitchenPage` / `TicketCard` tests: recall for a user without a token now may open `ManagerApprovalSheet`; card markup has extra classes `uncollected` / `flash`; `TicketDetailPane` renders a pickup banner for Completed tickets and an extra `GET api/kitchen/orders/{id}/amendments` when `AmendmentCount > 0` (the fake handler must answer or fail).
- bUnit `ChairPicker` tests that assert the exact `.chair-status-label` text: it now wraps a `StatusChip` (icon + label from `StatusPresentation`; "Free" vs the old `ChairDto.StatusLabel` wording may differ).
- bUnit `FloorMap`: each tile has a compact `StatusChip` (extra `data-testid="status-badge"`).
- bUnit `TableDetailsPage`: one more GET `api/bills/{id}/capabilities` per bill load; the "Preview / Print bill" button hides when the answer lacks `bill.print`; chairs query token `tableId:number`; the 15 s timer needs a cancellable clock only if a test sets `Reconnecting`.
- bUnit `MainLayout` / shell tests: `Mode` is now route-derived; a user without `kitchen.operate` on `/kitchen` sees the denied card instead of the page; More sheet has a "Kitchen view" link for `kitchen.operate` holders; `NotificationBell` / `KitchenHeader` need an `IServiceProvider` (always present in bUnit).
- bUnit `SignIn`: DEVICE_SECRET_INVALID / DEVICE_NOT_ENROLLED messages.
- bUnit `MenuAdminPage`: the edit sheet markup changed (`menu-edit-*` ids kept, new ones for tax/station/portions); needs GET `api/taxes`, `api/stations`, `api/modifier-groups` stubs.
- `ConflictHandlingTests` and other code calling `new WaiterApi(new WebApiClient(...))`: still compile (new parameters are optional).
- Any test that registers the client services and resolves `IFileHost` mocks: `PickImageAsync` is a default interface member.
- Android MAUI build: `MauiFileHost`, `MauiMenuCacheStore` (new), `MainActivity`.

## Phase 20 regression - 2026-12-03 (head d014c45 + Day End exceptions list)
Build: OK, 0 errors, 12 warnings (all in test projects), 4 m 49 s, after deleting `src/HotelPOS.Desktop/obj/Debug` (BG1002). Projects run one at a time, fully, `--no-build`
(`evidence/p20-<Project>.log`, `evidence/p20-regression-summary.txt`).

| Project | Passed | Failed | Skipped | Phase 19 | Run time |
|---|---|---|---|---|---|
| Domain | 812 | 0 | 0 | 812 | 8 s |
| Application | 562 | 0 | 0 | 561 / 1 failed | 15 m 41 s |
| Api | 316 | 0 | 0 | 316 | 2 m 23 s |
| Client | 480 | 0 | 0 | 480 | 4 m 48 s |
| Desktop | 710 | 0 | 2 | 709 / 2 | 2 m 7 s |
| **Total** | **2880** | **0** | **2** | 2878 / 1 failed | |

Versus the Phase 0 baseline (1917 passed, 2 skipped) this is +963 tests; versus the Phase 5 gate (2352), +528.

**The deadlock fix.** `ReservationIntegrityTests.ConcurrentBookingsSameChair_OneWins` failed once in Phase 19 because two reservations racing for one chair could lose as a Postgres
40P01 deadlock instead of the expected exclusion violation, and the exception surfaced wrapped as `InvalidOperationException`. `ReservationChairRows.IsDeadlock` plus catches in
`CreateReservation` / `UpdateReservation` now answer the lost race with the usual "already booked" Duplicate error. First full Application run after the fix: 562/562. Caveat: this is a race;
the deadlock could not be forced on demand, so one green run is consistent with the fix but does not prove it.

**Failures this phase:** none; no re-run, no assertion edited, skipped or weakened. **Flaky list:** nothing failed in Phase 20. Phase 19 history, both fixed: the reservation race above, and
`WebUiFixTests.RequestBill_ReloadsTheTable_SoTheBannerAndStatusShowWithoutAnotherTap` (test thread issue, `UnknownEventHandlerIdException`, fixed by invoking Find/Click on the renderer thread; green in the Phase 20 Client run).

**The six production bugs found by the Phase 19 test phase** (all fixed): line discount 0 not honoured; `ReservationStatus.AutoReleased` mapping; amend wrote waste ledger rows;
`ProgressBar` reduced-motion binding; pickup refusal message wiped by a refresh; reservation deadlock (above). Findings that need an owner decision are in `evidence/p19-app-notes.md` "Suspicious things".

**Code gap closed in this phase.** The Desktop Day End screen ignored `DayEndSummaryDto.Exceptions`. `DayEndViewModel.ExceptionLines` now adds one line per no-shift payment (bill, method, cashier, approver,
signed amount) to the "Exceptions to look at" card. New test `DayEndSummaryAndOutstandingTests.NoShiftPayments_FromTheSummaryExceptions_AreListedOnePerPayment_WithWhoApprovedThem`
failed first (`HasExceptions` false), then passed; the existing exception test is unchanged. The aggregate "Payments taken without a shift" line from the reconciliation is still shown.

**Skipped (2, Desktop, by design):** the end-to-end test in `EndToEnd/ApiProcess.cs` (needs `HOTELPOS_E2E=1`, PostgreSQL and a built Api) and
`LiveFlowScreenshots.CashierAndAdminFlow_AgainstTheRunningApi` (needs `HOTELPOS_LIVE_SCREENS=1` and a seeded Development API on port 5000). Neither was run here.

**Still NOT covered by anything in this report:**
- Device or emulator runs of the Android app (IME insets, font scale, hardware Back, real WebView layout, the nine UX11 viewports) - see `34_UX_TEST_MATRIX_STATUS.md`.
- Real printers (thermal receipts, KOT) - only fakes and print-text tests.
- Migrations applied to a copy of a REAL database (the tests apply them to empty PostgreSQL databases only) - Phase 21.
- Performance: no re-measure after Phases 16-19 in this run (separate agent, quiet machine).
- Windows scale/size cells outside those the render Theory covers (34), touch, maximize over a taskbar, eye-checks of dark/high-contrast.
- UAT with real staff, a clean-VM installer test, the phone check.

## Gap-closure wave 1 gate - 2026-12-04 (`feature/final-production-gap-closure` @ 221e23b; merges of fpg/floor, fpg/kitchen, fpg/billing, fpg/security)
Build: 0 errors. Each project run alone, `--no-build` (`evidence/fpg-gate-*.log`, `evidence/fpg-gate-progress.txt`).

| Project | Passed | Failed | Skipped | Phase 20 | Run time |
|---|---|---|---|---|---|
| Domain | 813 | 0 | 0 | 812 | 5 s |
| Application | 633 | 0 | 0 | 562 | 16 m 29 s |
| Api | 338 | 0 | 0 | 316 | 2 m 38 s |
| Client | 485 | 0 | 0 | 480 | 4 m 49 s |
| Desktop | 716 | 0 | 2 | 710 | 2 m 10 s |
| **Total** | **2985** | **0** | **2** | 2880 | |

Production fixes in the wave, each with a test written red first (see `fpg-*-notes.md`): BD-04b settle no longer closes Ready tickets / waiter home and Serve capability for paid orders / order-level cooking note on the board card (kitchen); chair-based keypad Occupy, empty seated draft adopted by the same waiter's order, reservation hold job, waitlist promotion API, paid-party auto-depart removed (floor, BD-29..32);
cash above the balance needs the tendered figure, receipt-printer exception cannot break a settled payment (billing, owner to confirm D1); device secret verified on every HTTP call and hub handshake, credential-readiness endpoint (security). Existing tests changed because of owner decisions are listed in each notes file; none was only weakened.
Infrastructure note: during the wave, parallel agents on one PostgreSQL produced `DROP DATABASE` cleanup timeouts that were re-run clean (floor, billing, security notes); the gate itself ran the projects one at a time.
Still not covered: devices, emulators beyond the spot-check, printers, performance on this build, UAT, the 2 skipped live tests. Wave 2 and the later verification agents will add their own sections.

## Final runs after wave 1 (2026-12-04; main @ 9f5c82c = PR #8 merged, CI green)
Each line is the last run recorded in the cited evidence file, on the branch named there. There was no single combined gate run on 9f5c82c by an agent on the laptop; the combined check is the CI run below. Counts are context, the named tests are the evidence.

| Step | Result | Evidence |
|---|---|---|
| Wave 2 (`fpg/wave2`) | Application 640 run / 640 passed (633 + 7 `WaiterTableCardsAfterPaymentTests`); Client 489 / 489 (485 + 4 `WaiterScreensTests.Waitlist`); Desktop 726: 723 passed, 2 skipped, 1 `AllScreens_RenderWithoutXamlOrBindingErrors` hit its own 180 s timeout on a busy machine and passed alone; Api first full run 338: 335 passed, 3 failed (two tests that encoded the old "settled table leaves My Tables" rule, changed to BD-29, 2/2 green; one realtime timing test green on rerun); Api not re-run in full after those fixes; Domain not run (no change) | `fpg-wave2-notes.md`, `fpg-wave2-*-full.log`, red/green logs |
| Windows UI (`fpg/uiwin`) | FinalWin 8/8 (opt-in); Desktop 714 passed + 1 skipped in one run, then the test host would not exit (the start-up deadlock below); re-run in partitions: everything except Rendering 700 passed + 1 skipped, Rendering except FinalWin 16 passed + 1 skipped | `fpg-uiwin-notes.md`, `fpg-uiwin-desktop.log` |
| Android UI (`fpg/uiandroid`) | Client 485 passed, 0 failed after the source fixes; one bUnit test added afterwards, run with the `ShellModeAndBackTests` filter (32 passed), so the suite is 486 | `fpg-uiandroid-client.log` |
| CI hang fix (`fpg/cihang`) | Desktop (Release, CI command) 732 passed, 2 skipped, 0 failed, three runs (190 s, 280 s, 280 s); Client 490 passed | `fpg-cihang-notes.md`, `fpg-cihang-run{1,2,3}.log` |
| Duplicate realtime events (`fpg/dupevents`) | Api 339 / 339 three times (2 m 45 s, 2 m 38 s, 4 m 03 s); Client realtime filter 33 passed; Desktop realtime filter 2 passed; RED run showed 8 items instead of 5 and 3 copies of one event | `fpg-dupevents-notes.md`, `fpg-dupevents-*.log` |
| Reservation race lost as a deadlock (FLR-022) | New `ALostRace_NamesTheChairs_EvenWhenTheTransactionIsUnusable` (healthy and aborted transaction); the Application suite was not re-run in full by an agent after this commit (CI run is the check) | commit f9d8d9b |
| **CI on GitHub Actions** | Green on main for 9f5c82c and on PR #8, run 47379506968: Linux (PostgreSQL), Windows desktop (WPF), Android build, GitGuardian | owner-reported run ids; `gh` is not authenticated in the agent sessions |

**Bugs that only CI found (all fixed with tests; the local runs on Windows had passed):**
1. Report CSV used `Environment.NewLine`; now always CRLF (RFC 4180). `ReportTests.Ranges_AreValidated_AndCsvHasABomHeaderAndTotals` failed on Linux (commit 54b8ae8).
2. SkiaSharp had no native library on Linux: logos, menu pictures and QR codes threw `DllNotFoundException` (4 Application tests); `SkiaSharp.NativeAssets.Linux.NoDependencies` added (54b8ae8).
3. WPF test start-up deadlock between parallel test classes hung the Windows job at 45 minutes (run 47334379893): Desktop tests are now serialised, the render timeout is a progress watchdog, CI steps have timeouts (aa3456c; `fpg-cihang-notes.md`). It also explains the earlier local "hung once" and 180 s observations.
4. A typo in the workflow YAML (`run: dotnet test` lost its space, 9297ed7).
5. A booking race lost as a PostgreSQL deadlock gave the generic "already booked" instead of naming the chairs (`RaceLostAsync`, f9d8d9b, FLR-022).
6. **Every hub event was delivered twice or more to a connection in several target groups, since Phase 12** (a role group plus permission groups; the Linux run showed every order event twice). One copy per connection now; Api tests assert exactly once (9d4f26d, RT-011). No local run had caught it because the old test waited for a count and compared in order.

Still not covered: physical devices, printers, real LAN, UAT, the 2 skipped live tests, the opt-in live screenshot flow.
