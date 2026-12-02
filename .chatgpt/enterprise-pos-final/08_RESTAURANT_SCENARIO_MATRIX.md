# 08 Restaurant Scenario Matrix

Columns per spec §29 (SC2). Rows are added by each phase gate with the test that proves them; Phase 19 completes the
matrix and the 22-step full-day simulation. Status: Planned / Automated (test name) / Manual / Blocked.

| ID | Family | Scenario (04 ref) | Role · Device | Proof | Status |
|---|---|---|---|---|---|
| S-SEAT-01 | Seating | Three groups share one table, each on its own chairs (TC1, TC2) | Waiter · Android/Desktop | Application `ChairLifecycleTests.ThreeGroupsAsync` setup, `SeatingConcurrencyTests`; Api `TableBillLetterChairSeatingTests` | Automated |
| S-SEAT-02 | Seating | Two waiters take the same chair at once: one wins, the loser is told which chair (TC5, FLR-022) | Waiter | `SeatingConcurrencyTests.TwoWaitersSameChairConcurrently_OneWins_LoserGetsChairConflictNamingTheChair`; Client `ChairConflict_KeepsTheCart_AndNamesTheChair` | Automated |
| S-SEAT-03 | Seating | Two waiters seat different chairs of one table at once: both succeed (FLR-010) | Waiter | `SeatingConcurrencyTests.TwoWaitersDifferentChairsSameTableConcurrently_BothSucceed` | Automated |
| S-SEAT-04 | Seating | Group A pays: A's chairs PaidSeated, B and C untouched, table not Available (TC6, FLR-004) | Cashier | `ChairLifecycleTests.PayingGroupA_LeavesBAndCUntouched_AndAChairsPaidSeated` | Automated |
| S-SEAT-05 | Seating | A paid group leaves: only its own chairs free (TC8) | Waiter/Manager | `ChairLifecycleTests.DepartedGroup_FreesOnlyItsChairs`; Client `Details_PaidGroup_OffersMarkDeparted_AndPostsIt`; Desktop `MarkDeparted_ForAPaidGroup_CallsTheServer_ForTheOwnerOrAManagerOnly` | Automated |
| S-SEAT-06 | Seating | A paid group that never presses "departed" is released after the set minutes (BD-01) | System | `ChairLifecycleTests.PaidSeatedGroup_IsAutoDepartedAfterTheConfiguredMinutes`, `AutoDeparture_FollowsTheSettingAndNeverTouchesGroupsStillBeingServed` | Automated |
| S-SEAT-07 | Seating | Chairs wiped before reuse (Floor.CleaningRequired) | Waiter | `ChairLifecycleTests.CleaningRequired_DepartedChairsGoToCleaningUntilMarkedClean`; Client `Details_CleaningChairs_OfferMarkClean_ToThoseWhoOperateTables`; Desktop `MarkChairsClean_OnlyWhenSomeChairIsCleaning_...` | Automated |
| S-SEAT-08 | Seating | Dine-in order without chairs gets guest-count free chairs, or is refused (FLR-002) | Waiter · Desktop | `ChairAllocationTests.DineInWithoutChairs_AllocatesGuestCountFreeChairs`, `DineInNeedingMoreChairsThanFree_IsRefused`; Desktop `OrderBuilderChairTests` | Automated (table-level Occupy remainder open, see 03 FLR-002) |
| S-SEAT-09 | Seating | Walk-in, reservation and waitlist seated through one path (FLR-017/019) | Host | `ChairAllocationTests.SeatParty_WalkIn_...`, `WaitlistSeat_AllocatesChairs`, `ReservedChair_OnlyTheReservationCanTakeIt` | Automated |
| S-SEAT-10 | Seating | A guest leaves early: one chair released, the group keeps the rest (FLR-011, TC4) | Waiter · Android/Desktop | `ChairChangeTests.CustomerLeavesEarly_ReleasesOneChair_GroupKeepsTheRest`; Client `Details_OwnGroupWithSeveralChairs_CanReleaseOne_AndNotTheLastOne`; Desktop `ReleaseChair_OfAGroupWithSeveralChairs_...` | Automated |
| S-SEAT-11 | Seating | Group changes or moves chairs without orphaning one (FLR-003) | Waiter/Manager | `ChairChangeTests.ChangeChairs_OverlappingSet_LeavesNoOrphanOccupiedChair`, `MoveWithStaleRowVersion_Conflicts`, `AnotherWaiter_CannotChangeOrMoveMyGroup_ManagerCan` | Automated |
| S-SEAT-12 | Seating | Abandoned draft gives up its chairs after the hold time; a seated party is not abandoned (FLR-012, BD-02) | System | `DraftHoldTests.AbandonedDraft_ReleasesChairsAfterTheHoldWindow`, `ASeatedParty_IsNotAnAbandonedDraft_UntilItStartsOrdering` | Automated |
| S-SEAT-13 | Seating | Two bookings of one chair at the same time: one wins, the refusal names the chair (FLR-018) | Manager/Host | `ReservationIntegrityTests.OverlappingReservationsForTheSameChair_AreRefused_NamingTheChair`, `ConcurrentBookingsSameChair_OneWins`, `PartyLargerThanSelectedChairs_IsRefused` | Automated |
| S-SEAT-14 | Seating | The floor shows who sits where without leaking another group's order (TC3, UX9, FLR-024/025) | All | `ChairHistoryTests.TableStatusEvent_HasNoOrderIdentity`, `ReducingCapacity_KeepsAllocationHistory`; Client `TableCard_SaysHowManyAreSeated_AndWhichBills`, `Details_TappingAnotherGroupsChair_ShowsWhoseBillItIs_AndOpensNothing`; Desktop `Tile_SaysHowManyAreSeated_...` | Automated (no device or screenshot check) |
| S-MERGE-01..13 | Merged tables | §28 merged list (MT1–MT9) | Waiter/Manager | Phase 5 tests | Planned |
| S-ORD-01..17 | Orders | §28 order list (AO1–AO5, DR1–DR3) | Waiter/Cashier | Phase 6 tests | Planned |
| S-KIT-01..14 | Kitchen | §28 kitchen list (KT1–KT5) | Kitchen/Waiter | Phase 8 tests | Planned |
| S-CASH-01..20 | Cashier | §28 cashier list (CA, BL, PS) | Cashier/Manager | Phases 9–10 tests | Planned |
| S-REC-01..13 | Recovery | §28 recovery list (RC1–RC3) | All | Phase 17 tests | Planned |
| S-DAY-01 | Full day | 22-step simulation (SC1) | All | Phase 19 | Planned |

Detailed per-scenario columns (preconditions, start state, actions, expected UI/API/DB/kitchen/stock/chairs/money/
events, actual, evidence) are filled in the per-family tables below as each phase lands.
