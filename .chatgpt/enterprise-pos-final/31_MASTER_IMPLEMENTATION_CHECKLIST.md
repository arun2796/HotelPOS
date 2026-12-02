# 31 Master Implementation Checklist

Tick only with evidence (commit id + test name or evidence file). `[~]` = in progress, `[!]` = blocked (say why).

## Phase 0 — Baseline
- [x] Branch `feature/enterprise-restaurant-pos-final` from `main` 6e770eb (= origin/main)
- [x] Solution build: OK, 0 errors, 5 warnings, 5 m 18 s — `evidence/phase0-build.log`
- [x] Tests: Domain 451, Application 358, Api 269, Client 297, Desktop 542 (+2 skipped) = 1917 passed, 0 failed — `evidence/phase0-test-*.log`
- [x] Performance baseline harness + first numbers (Phase 16 baseline task) — 24; tools/HotelPOS.LoadTest (profiles, seeding, cold/warm probes, p50/p95/p99, JSON, run-profile.ps1); 6 runs in evidence/perf; finding PERF-001

## Phase 1–2 — Audit and registers
- [x] Area audits 09, 11 (+12), 14, 16, 17, 18, 21, 22, 05, 26 (read-only, file:line evidence)
- [x] 03 master issue register (149 rows), 04 requirements, 38 decisions, 30 master plan
- [x] P0s re-verified in source by planner
- [ ] 06 module/screen inventory (from 21 + 22 inventories) — do in Phase 14/15 start
- [x] 07 state transition matrix — Phase 3 Task 1 (37ec154)
- [ ] 08 scenario matrix — skeleton exists; filled per phase, completed in Phase 19

## Phase 2B — P0 containment (`plans/P02B_P0_CONTAINMENT.md`)
- [x] T1 Full refunds counted once (SHF-001, RPT-001) — tests ExpectedCash_AfterAFullCashRefund_StillMatchesTheDrawer, PaymentsReport_AfterAFullRefund_ShowsTheSaleTheRefundAndZeroNet; Cash+Reports classes 53/53
- [x] T2 Payment never completes unprepared tickets (BIL-001, KIT-002) — tests CloseOnSettle_* (Domain), SettlingATakeawayBeforeItIsCooked_*, SettlingADineInWithReadyFood_* (Application); Billing+Kitchen+Cash 64/64, Orders+Floor+Reports+Print 126/127→fixed test premise, Api 269/269
- [x] T3 Durable per-append keys (ORD-001) — tests AppendRetriedAfterALaterAppendCommitted_*, AppendKey_ReusedOnAnotherOrder_*; Orders+Stock 44/44, Api 269/269, Domain 456/456; migration Phase37_OrderBatchKeys
- [x] T4 Merge keeps kitchen state, refuses drafts (KIT-001, ORD-004/005, STK-003) — MergeOrdersTests (4); Orders+Floor+Kitchen+Billing 115/115, Api 269/269, Domain 456/456
- [x] T5 Multi-group table never opens group A by default (FLR-001) — Client Details_TableWithTwoGroups_*, Desktop TableGroupsViewModelTests (2); Client 298/298, Desktop 544/544 (+2 skipped as baseline), Api 269/269
- [x] T6 Uncertain sends survive; identical retry body (DRF-002, RT-001, ORD-002) — Client 302/302 (3 page tests RED→GREEN + 1 store test), Desktop 546/546 +2 skipped (2 new, RED with guard off; the render test timed out once in a slower full run and passed alone and on re-run), Api 270/270, Application LookupByKey_* passes
- [x] T7 Phase gate — build 0 errors; Domain 456, Application 369, Api 270, Client 302, Desktop 546 (+2 skipped) = 1943 passed, 0 failed (evidence/p2b-*); 28, 33, 39 written

## Phase 3 — State machines (`plans/P03_STATE_MACHINES.md`)
- [x] T1 07 matrix pinned by tests — commit 37ec154; TransitionMatrixTests (121 order + 36 kitchen pairs + 1 enum guard), TransitionMatrix filter 158/158 passed (Domain 456 -> 614 cases)
- [x] T2 Accept = Preparing — Domain Accept_MovesANewTicketDirectlyToPreparing_AndStampsStartedAt, LegacyAcceptedTicket_CanBeMarkedReady (+AcceptOrStart), matrix rows New->Accepted removed and Accepted->Ready added; Application Accept_StartsPreparingAtOnce_*, LegacyAcceptedTicket_CanBeMarkedReady_AndStillDrivesTheOrder; Domain 617/617, Application Kitchen+Billing+Cash+Reports 86/86 (after 1 test premise fix), Api 270/270. KIT-009 server part (client part Task 5)
- [x] T3 PickupKind (KIT-004) — Domain Complete_RecordsWaiterPickup, Complete_CanRecordAManagerOverride, HandOver_RecordsCounterHandover_OnlyFromReady, CloseOnSettle_RecordsSettledHandover, ATicketThatWasNeverCompleted_HasNoPickupKind; Application PickedHistoryForWaiter_ExcludesSettledHandovers; migration Phase38_KitchenPickupKind
- [x] T4 TableOccupancy single writer (FLR-013) — Domain TableOccupancyTests (16 cases; Domain 638/638, Application full 378/378, Api 270/270 incl. TwoGroups_ReadyAndOrdering_TableShowsReady, OneGroupPaidOut_OtherStillPreparing_TableShowsPreparing, NoGroups_NoOccupiedChairs_TableAvailable, GuestCount_IsTheSumOfActiveGroups, CurrentOrderId_IsTheOldestActiveGroup); Application Floor.TableOccupancyTests (6; 4 RED on the old writers: AGroupSubmittingLater_DoesNotHideAnotherGroupsReadyFood, AGroupAskingForTheBill_IsNotHiddenWhenAnotherGroupSubmits, AnotherGroupsTicketBecomingReady_*, AGroupThatIsNotTheOldestPaying_UpdatesTheGuestCount; plus SettlingGroupA_LeavesTableBusyWhileGroupBIsSeated, CancellingTheOnlyGroup_FreesTheTable)
- [x] T5 Kitchen UI (KIT-009) — Client KitchenBoardTests.LegacyAcceptedTicket_SitsInPreparing_WithMarkReadyOnly_AndNoStartButton, KitchenRulesTests row Accepted->Preparing/ready, WaiterScreensTests.Details_ConfirmPickup_IsOfferedOnlyToWaitersAndManagers (3); Desktop KitchenBoard_HasNoStartButton_AndShowsAcceptedInPreparing, TableDetails_ConfirmPickup_IsNotOfferedToARoleTheServerRejects; Client 306/306, Desktop 548 (+2 skipped as baseline)
- [x] T6 Phase gate — build 0 errors; Domain 638, Application 378, Api 270, Client 306, Desktop 548 (+2 skipped) = 2140 passed, 0 failed (evidence/p03-*); 07, 28, 33, 39 written

## Phase 4 — Tables/chairs (`plans/P04_TABLE_CHAIR.md`)
- [x] T1 schema + settings — Domain ChairTests (12: Chair_FreeToOccupiedToPaidSeatedToCleaningToFree, Chair_OccupyRefusesPaidSeatedAndCleaning x2, paid-seated/clean/cleaning/reserve guards, enum append-only, OrderChair reason + hold); Application SettingsTests FloorSettings_* (5; 3 RED before SettingRules); migration Phase39_ChairLifecycle applied on an empty DB by the fixture
- [x] T2 paid != departed (FLR-004, TC6, TC8) - Application ChairLifecycleTests (14; 7 RED against the old settle path: PayingGroupA_LeavesBAndCUntouched_AndAChairsPaidSeated, DepartedGroup_FreesOnlyItsChairs, CleaningRequired_DepartedChairsGoToCleaningUntilMarkedClean, PaidSeatedGroup_IsAutoDepartedAfterTheConfiguredMinutes, NewGroupCannotTakePaidSeatedChairs, PayingTheOnlyGroup_KeepsTheTableOccupied..., AutoDeparture_...); Domain TableOccupancyTests Cleaning x4
- [x] T3 seating concurrency (TC5, FLR-010, FLR-022) - Application SeatingConcurrencyTests (4: TwoWaitersSameChairConcurrently_OneWins_LoserGetsChairConflictNamingTheChair, TwoWaitersDifferentChairsSameTableConcurrently_BothSucceed [RED with the table lock disabled: "Bill A was just taken"], AssigningAChairAnotherGroupHolds_NamesTheChair, TheChairsOfATable_CarryTheirQualifiedLabel); Client ChairConflict_KeepsTheCart_AndNamesTheChair; Api chair-lock test asserts CHAIR_CONFLICT naming C2
- [x] T4 chairs mandatory, SeatParty (FLR-017/019/020 fixed, FLR-002 part-fixed) - Application ChairAllocationTests (11; 6 RED with the allocation disabled: DineInWithoutChairs_AllocatesGuestCountFreeChairs, DineInNeedingMoreChairsThanFree_IsRefused, WaitlistSeat_AllocatesChairs, SeatParty_WithoutChairs_..., plus ReservedChair_OnlyTheReservationCanTakeIt, ItemChairMustBelongToTheOrder x2, AChairBeingCleaned_IsNeverGivenToANewGroup); Domain Chair_AwaitingBillReturnsToOccupied (reopen bug); Desktop OrderBuilderChairTests (5; 3 RED with the chair load disabled, e.g. NewOrderOnSharedTable_ShowsOccupiedChairsDisabled)
- [x] T5 change/move chairs (FLR-003, FLR-008, FLR-011 server, FLR-016 part) - Application ChairChangeTests (11: ChangeChairs_OverlappingSet_LeavesNoOrphanOccupiedChair, CustomerLeavesEarly_ReleasesOneChair_GroupKeepsTheRest, AnotherWaiter_CannotChangeOrMoveMyGroup_ManagerCan, MoveWithStaleRowVersion_Conflicts, MoveOrder_OnTheSameTable_IsRefused_NoChairIsOrphaned [RED with the guard removed], ...); commits T1 af0e73b, T2 4e34e9b, T3 5538be2, T4 4ee7f0b, T5 e93732e; T1-5 run: Domain 658, Application 423, Api 270, Client 308, Desktop 553 (+2 skipped), build 0 errors (evidence/p04-t5-*)
- [x] T6 draft holds expire (FLR-012, BD-02) - Application DraftHoldTests (7: AbandonedDraft_ReleasesChairsAfterTheHoldWindow, AbandonedDraftWithItems_KeepsTheOrder_ButGivesUpChairsAndBillLetter, SendingAnExpiredDraft_TakesFreeChairsAgain_OrNamesTheOnesThatWentToSomeoneElse, EveryChangeToTheDraft_RefreshesTheHold, SendingTheDraft_EndsTheHold, ASeatedParty_IsNotAnAbandonedDraft_UntilItStartsOrdering, HoldWindow_FollowsTheSetting; RED = compile errors, the command did not exist); Application Floor+Orders+Billing 165/165, Api 270/270 (evidence/p04-task6-tests.txt)
- [x] T7 reservations integrity (FLR-018 part-fixed) - Application ReservationIntegrityTests (7: OverlappingReservationsForTheSameChair_AreRefused_NamingTheChair, ConcurrentBookingsSameChair_OneWins, PartyLargerThanSelectedChairs_IsRefused, TheDatabaseItselfRefusesTwoBookedRowsForOneChairAndTime, AWholeTableBooking_HoldsEveryChair, CancelledOrSeatedReservation_ReleasesItsChairsForANewBooking, UpdatingAReservation_MovesItsChairRows_AndIgnoresItself; RED = compile errors); migration Phase40_ReservationChairs (evidence/p04-task7-tests.txt)
- [x] T8 privacy + history (FLR-024, FLR-025 fixed) - Application ChairHistoryTests (4: ReducingCapacity_KeepsAllocationHistory [RED: chairs and their links were deleted], TableStatusEvent_HasNoOrderIdentity [RED: event carried OrderId/OrderNumber], ReducingCapacity_IsRefusedWhileAChairIsAllocated, ASeatTheTableLost_CannotBeGivenOut); Desktop TableMapViewModelTests StatusEvent_KeepsTheKnownOrder_AndAFreedTableForgetsIt, ATableThatJustGotAGroup_ReadsItsGroupsFromTheServer; migration Phase40_OrderChairsRestrict (evidence/p04-task8-tests.txt)
- [x] T9 floor UI groups + client buttons (TC3, UX9, FLR-011 client part) - Client WaiterScreensTests.ChairGroups (11: TableCard_SaysHowManyAreSeated_AndWhichBills, ChairChips_ShowPaidSeatedAndCleaningWithIconAndLabel_..., ChairTap_OpensAGroupTheViewerMaySee_AndOtherwiseSaysWhoseBillItIs, Details_TappingAnotherGroupsChair_ShowsWhoseBillItIs_AndOpensNothing, Details_PaidGroup_OffersMarkDeparted_AndPostsIt, Details_MarkDeparted_IsHiddenWithoutThePermission, Details_AnotherWaitersPaidOrder_OffersNoMarkDeparted_ButAManagerDoes [name kept: the manager half is the Desktop test], Details_CleaningChairs_OfferMarkClean_ToThoseWhoOperateTables, Details_CleaningChairs_NoMarkCleanWithoutTablesOperate, Details_OwnGroupWithSeveralChairs_CanReleaseOne_AndNotTheLastOne, Details_GroupWithOneChair_HasNoReleaseChairAction); Desktop ChairGroupsTests (7: Tile_SaysHowManyAreSeated_AndWhichBills_AndFollowsChairEvents, ChairChips_Carry..., TappingAChip_..., MarkDeparted_ForAPaidGroup_CallsTheServer_ForTheOwnerOrAManagerOnly, ReleaseChair_..., MarkChairsClean_...); RED = compile errors (SeatedSummary, ChairTapRouting, ChairChips ... did not exist); also made deterministic: Api Acceptance_ChairPartyFlow (waits for both chair events), Client Builder_ContinueOrder_PerItemDineInOrParcel (waits for the navigation) (evidence/p04-task9-tests.txt)
- [x] T10 Phase gate - build 0 errors; Domain 661, Application 441, Api 270, Client 319, Desktop 562 (+2 skipped) = 2253 passed, 0 failed (evidence/p04-*); 03, 07, 08 (S-SEAT-01..14), 09, 28, 32, 33, 39 updated. Phase 4 complete; resume at Phase 5 (plans/P05_MERGED_TABLES.md)

## Phase 5 — Merged tables (`plans/P05_MERGED_TABLES.md`)
- [x] T1 TableGroup aggregate + persistence (FLR-014 fixed, FLR-015 base, FLR-023 part) - Domain TableGroupTests (19: Open_..., Join_RefusesOutOfServiceBillingAndForeignOccupied x6, Open_RefusesAPrimaryThatCannotLeadAParty x3, Join_RefusesAPrimaryOfAnotherGroup_NoCycleCanForm, Remove_RefusedWhileChairsActive_AndFreesTheTableOtherwise, Close_..., ...; RED = compile errors, TableGroup did not exist); Application TableGroupPersistenceTests (4: ConcurrentJoinOfTheSameTableIntoTwoGroups_OneWins_TheOtherIsStopped, TheDatabaseRefusesASecondOpenMembership_..., AGroupKeepsItsSharedOrder_AndTheOrderPointsBack, Backfill_TurnsOldMergesIntoGroups_AndListsWhatItCannotResolve -> evidence/p05-backfill-unresolved.txt); migration Phase41_TableGroups (evidence/p05-task1-tests.txt)
- [x] T2 one command set, legacy routes mapped (FLR-015, FLR-021 fixed; MT6, MT9) - Application TableGroupCommandTests (21: JoinScenarios x15 [two empty, three empty, empty into occupied group, duplicate join, reserved companion within the window / manager override / waiter override, out of service, after bill requested, after partial payment, after full settlement, cyclic, unrelated occupied, companion with own order, primary with two bills], MergeAndJoinRoutes_ProduceTheSameGroupState_AndOneActiveJoinRow, ConcurrentJoinOfTheSameTable_TwoCommands_OneWins_..., RemoveTableFromGroup x2, JoinAndRemove_PublishTableGroupChanged_..., TheGroupEnds_WhenItsPartyIsCancelled_...); Api TableGroupApiTests (2); RED = compile errors; evidence/p05-task2-tests.txt
- [x] T3 cross-table chairs and one order (FLR-005 fixed; MT1, MT2, MT4) - Application JoinedTableOrderTests (11: TenGuests_T01FourPlusT02Six_OneOrderWithChairsOnBothTables, OpeningMemberTable_ReturnsThePrimaryOrder_AndNeverStartsASecondOne, OpeningMemberTable_OfAnotherWaitersParty_..., ChairOneOnT01AndChairOneOnT02_AreDistinct, ChairOfATableOutsideTheGroup_IsRefused_ByReferenceAndById, BareChairNumbers_StillMeanTheOrdersOwnTable, ChairsCanBeAddedLaterOnTheCompanion_AndReleasedAgain, ChairEvents_NameEachChairsOwnTable, ACompanionThatHasAnOrderOfItsOwn_AnswersTableGroupHasSeparateOrder, ...); Api TableGroupApiTests.JoinedTables_PrimaryOrder_CanLockChairsOnBothTables_AndOccupancyIsPerTable; Client WaiterScreensTests.JoinedTables (3: ChairPicker_JoinedGroup_RendersQualifiedChairLabelsPerTable, ...); Desktop JoinedTableChairsTests (2); evidence/p05-task3-tests.txt
- [x] T4 serving table and group-wide release (FLR-006, FLR-016 fixed; MT5) - Application JoinedTableSettlementTests (6: KotLinesCarryServingTable_OneTicketForBothTables, AServingTableOutsideTheGroup_IsRefused_..., SettlingSharedOrder_FreesChairsOnBothTables_AndClosesGroupAtDeparture, CancellingTheSharedOrder_..., WithCleaningRequired_TheGroupEndsOnlyWhenTheChairsOfEveryTableAreClean, MovingAGroupedOrder_MovesAllMembersOrIsRefused); Desktop Kot_GroupsTheDishesByTheTableTheyAreServedAt, ATicketLine_OfJoinedTables_NamesTheTableTheDishIsServedAt; Client TicketCard_JoinedTables_ShowsTheTableEachDishIsServedAt; migration Phase41_ServingTable; evidence/p05-task4-tests.txt
- [ ] T5 consolidation preview
- [ ] T6 map + unmerge + no double count
- [ ] T7 no equal-share order split
- [ ] T8 gate

## Phase 6 — Orders/drafts (`plans/P06_ORDERS_DRAFTS.md`)
- [ ] T1 draft identity · [ ] T2 stale drafts · [ ] T3 pending sends · [ ] T4 append rules/withdraw/supplemental · [ ] T5 held orders · [ ] T6 workspace existing vs new · [ ] T7 concurrency · [ ] T8 gate

## Phases 7–22 (write plan file at phase start from the brief in 30)
- [ ] 7 Waiter workflow
- [ ] 8 Kitchen/KOT/pickup/KOT printing
- [ ] 9 Cashier workspace
- [ ] 10 GST/payment/shift
- [ ] 11 Menu/portions/stock
- [ ] 12 Roles/security
- [ ] 13 Design system
- [ ] 14 Windows shell + screens
- [ ] 15 Android responsive
- [ ] 16 Performance (baseline + optimise) — 24, 25
- [ ] 17 Realtime + recovery
- [ ] 18 Reports + printing
- [ ] 19 Scenario matrix + concurrency — 08, 34
- [ ] 20 Regression + device + perf validation — 23, 33
- [ ] 21 Release builds / installer / APK (owner go-ahead needed) — 36
- [ ] 22 UAT + final readiness — 35, 37
