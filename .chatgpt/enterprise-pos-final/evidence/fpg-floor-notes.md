# FPG-FLOOR notes (branch fpg/floor, from 751edf8)

Scope: seating, chairs, merged tables, reservations. Owner decisions recorded as BD-29..BD-32 in 38 (only shared doc edited).

## Commits
- d09c9d6 chair-based seating for keypad Occupy and reservations; paid-party auto-depart sweep removed
- 2573601 CreateOrder adopts the seated party; ReleaseTable; reservation hold job; waitlist promotion; tests
- d5d9f5b authorization-matrix snapshot line; concurrent-Occupy test follows the new status
- (final) notes + logs

## Fixed / built (IDs)
- FLR-002 remainder (BD-30): `POST api/tables/{id}/occupy` on a table with active chairs is now an adapter over SeatParty (lowest free chairs, one per guest;
  `NOT_ENOUGH_CHAIRS` message when fewer). The stale-row-version loser still gets CONCURRENCY_CONFLICT (table locked, reloaded, version compared).
  `SeatReservation` without named chairs on a chaired table now goes through SeatParty too (the old `Table.Occupy` fallback remains only for tables with no active chair).
  SeatParty releases the whole-table hold of an unnamed booking down to one chair per guest. Desktop and Blazor "seat reservation" no longer call Occupy afterwards (the server already seated the party).
- Old keypad flow keeps working: `CreateOrder` with no chairs named by the SAME waiter on a table holding an empty seated draft takes that draft over (fills it,
  tops up chairs to the guest count, also across joined tables). No second group, no double chairs. Another waiter gets TABLE_NOT_AVAILABLE.
  `ReleaseTable` on a table whose party is an empty seated draft cancels that draft (same ownership rule as cancelling an order) and frees the chairs.
- BD-29 (owner): chairs of a paid party are released ONLY by an explicit Departed. Removed `ReleasePaidSeatedGroupsCommand` and `PaidSeatedReleaseService`.
  `Floor.PaidSeatedReleaseMinutes` stays as an inert key (SettingsTests still assert it), hidden from the desktop Floor settings section, seed text says "no longer used".
  Draft-hold expiry (BD-02) is unchanged and touches only unsent drafts.
- FLR-018 remainder (BD-31): `ChairReservationSync.ReserveOpeningReservationsAsync` marks Free chairs of a Booked reservation Reserved once its window opens (start within 60 min),
  run every 30 s by `ReservationAutoReleaseService` before the overdue sweep; freeing on cancel / no-show / seat / overdue already existed and is now tested end to end.
- FLR-019 follow-up (BD-32): `PromoteWaitlistCommand` + `POST api/reservations/waitlist/promote/{tableId}` seats the longest-waiting party that fits the free chairs.
- Merged tables: owner scenario tested end to end (no production change was needed).

## Tests added (Application, real PostgreSQL unless noted)
- ChairedSeatingPathTests (14 results incl. a 5-case theory): Occupy_OnAChairedTable_AllocatesOneRealChairPerGuest, Occupy_ThenALaterChairPickOnTheSameChairs_IsRefusedAsAChairConflict,
  Occupy_WithMoreGuestsThanChairs_IsRefusedWithAClearMessage_AndSeatsNobody, Occupy_StillRefusesAStaleRowVersion_WithoutSeatingAnybody,
  SeatingAReservationWithNoChairsNamed_OnAChairedTable_TakesRealChairs, NoSeatingPath_CanSeatAChairedTableWithoutChairs(KeypadOccupy|SeatParty|SeatReservation|SeatWaitlist|CreateOrderWithoutChairs),
  OccupyThenOrder_TheOrderTakesOverTheSeatedParty_NoSecondGroup_NoDoubleChairs, OccupyThenOrderForMoreGuests_TopsUpTheChairs,
  OccupyThenAnotherWaitersOrder_IsRefused_TheSeatedPartyBelongsToTheFirst, ReleasingAKeypadSeatedTable_BeforeAnythingWasOrdered_FreesTheChairs.
- ChairScenarioTests (11): OneTable_ThreeIndependentCustomerGroups, ConcurrentSelectionOfTheSameChair_OneWins_TheOtherGetsChairConflictNamingTheChair, OccupiedChairs_CannotBeReused,
  FreeChairs_RemainSelectable_WhileOthersAreTaken, GroupSpecificOrderSelection_EachGroupSeesItsOwnOrder, PartialDeparture_OneGroupLeaves_OthersKeepTheirChairsAndOrders,
  ReservationSeating_PartyTakesExactlyItsBookedChairs, WaitingListSeating_PartyTakesFreeChairsOfTheChosenTable, PaidCustomers_RemainSeated_NoTimerFreesThem_OnlyDepartedDoes,
  Cleaning_DepartedChairsAreCleanedBeforeReuse, ChairRelease_OnlyTheLeavingGuestsChairIsFreed.
- MergedTableScenarioTests (4): OwnerScenario_TenGuestsOnT01AndT02_OneOrderOneBill_PaidInParts_Departed_EverythingReleased (join keeps layout, 10 chairs, shared order, 2 extra KOT batches from both tables,
  serving table per item, ONE bill, cash part + card rest, daily-sales report counts 1 bill, Departed frees 10 chairs and separates tables, group Closed),
  ConcurrentMergeRequestsForTheSameTable_OneWins, ExistingOrdersOfOnePartyConsolidate_IntoOneOrderAndOneBill, AnUnrelatedCustomersOrder_IsRejected_FromTheMergedGroup.
- ReservationHoldJobTests (5): AFarAwayBooking_HoldsNothingYet_ThenItsChairsBecomeReservedWhenTheWindowOpens, TheHoldJob_NeverTouchesAChairSomeoneIsSittingOn,
  CancellingOrNoShow_FreesTheHeldChairs, AnOverdueBooking_IsReleasedByTheSweep_AndNotReservedAgainByTheHoldJob, WaitingListPromotion_SeatsTheLongestWaitingPartyThatFitsTheFreeChairs.
- ChairLifecycleTests: PaidSeatedGroup_IsNeverAutoDeparted_ByAnyTimer, TheAutoDepartSweep_NoLongerExists (replace the two sweep tests, see below).
- Api: FloorSeatingApiTests (3): OccupyRoute_OnAChairedTable_SeatsTheGuestsOnRealChairs, OccupyRoute_WithMoreGuestsThanChairs_IsRefused_AndSeatsNobody, TheApiHost_HasNoTimerThatReleasesPaidChairs.
- RED seen first for: all keypad-Occupy / reservation-without-chairs tests (9 of 10 failed before the change). NOT seen RED: TheAutoDepartSweep_NoLongerExists and the hold-job tests were written
  in the same pass as their code (honest gap); the hold-job tests assert behaviour that did not exist before (method added by this work).

## Existing tests changed and why (all owner-decision driven, no assertion was only weakened)
- ChairLifecycleTests.PaidSeatedGroup_IsAutoDepartedAfterTheConfiguredMinutes and AutoDeparture_FollowsTheSettingAndNeverTouchesGroupsStillBeingServed: asserted the sweep (BD-29 removes it).
  Replaced by tests that assert the opposite (chairs stay PaidSeated for days; setting is inert; only Departed frees).
- FloorTests: Occupy_WithCurrentRowVersion..., TwoConcurrentOccupies..., Release_FromOccupied...: status is now Ordering (empty seated order) instead of Occupied; realtime assertions filtered to TableStatusChanged
  (chair events are now also published). Release_FromOccupied events now [Ordering, Available].
- OrderTests.Cancel_LeavesGuestsSeated_WhenTheTableWasOccupiedBeforeTheOrder -> renamed Cancel_AfterAKeypadOccupy_FreesThePartysChairsAndTheTable: the party's order is the seated party, so cancelling it frees the table.
- TableGroupCommandTests.JoinScenarios("unrelated-occupied-table"): error code TABLE_GROUP_HAS_SEPARATE_ORDER (was TABLE_HAS_OTHER_GUESTS) because the keypad party is now an order.
- Api: FloorApiTests (2), Phase27ApiTests (status Ordering; and cancel now frees the primary so the later `release` call is gone and replaced by an Available assertion),
  LiveFindingsApiTests.SeatingAReservation_... (NotBe(Available)), TableGroupApiTests.Join_OfATableWithOtherGuests... (new code), authorization-matrix.txt (+1 line for waitlist promote).

## Rulings (Ruling: what - why - cost if wrong)
- Ruling: keypad Occupy is an adapter (not refused) - the Desktop keypad and the Phase 27 occupy-merge-order flow are the owner's demo flow and ~20 Api tests use it; refusing would break them - if wrong, one route returns a clear error instead.
- Ruling: CreateOrder adopts only the SAME waiter's empty seated draft - another waiter must not hijack a party - cost: a second waiter must cancel/release first.
- Ruling: the adapter-seated status is Ordering (derived from a draft order), not Occupied - existing derivation, no new state - cost: clients that match `Occupied` literally for these tables.
- Ruling: Floor.PaidSeatedReleaseMinutes kept inert, not dropped - existing settings files and SettingsTests keep loading - cost: a dead key.
- Ruling: multi-table reservations NOT implemented (register has no approved scope; one table per booking, BD-31) - cost: a party needing two tables books one and joins at arrival.
- Ruling: waiting-list promotion is a manual command, no automatic seating and no client button yet - automatic seating of strangers is an owner decision - cost: staff call the endpoint (or the UI follows later).
- Ruling: merge scenario "unrelated customer" = other waiter's order cannot be consolidated (FORBIDDEN), other table cannot be a serving table, a table with another order cannot join - existing rules.

## NOT done
- No Desktop/Android button for waitlist promotion; no screenshots/hardware/UAT; the empty-seated-party Release is API/adapter only (Desktop ShowRelease still keys on `Occupied && no order`, so a keypad-seated table shows the order draft instead).
- Old clients that call Occupy and then create an order with a DIFFERENT waiter account get TABLE_NOT_AVAILABLE.
- CreateOrder idempotency replay after an adopted order is submitted: the first-time key is recorded, so replay works; a replay of a keyed request that adopted a draft was not separately tested.
- Docs 03, 07, 28, 31, 32, 33, 39 not edited (integrator): FLR-002 and FLR-018 can move to Fixed; BD-01 auto-release text in 07/10/28/39 is superseded by BD-29.

## Test-run notes
- The machine was shared by five agents; many xUnit runs reported a spurious second "Failed ... [1 ms] Test Collection Cleanup Failure (Database)" row per test
  (DROP DATABASE timeout under load). Counts in the logs double-count those; the real results are the rows with an error message.
- Api tests run from an out-of-repo OutDir fail the two tests that locate the repository (AuthorizationMatrix snapshot, static security); those were re-run in-repo.
- Logs: fpg-floor-*.log in this folder.

## Final counts (logs: fpg-floor-domain-full.log, fpg-floor-application-full.log, fpg-floor-api-full.log, fpg-floor-api-inrepo-checks.log, fpg-floor-client.log, fpg-floor-desktop.log)
- Domain: 812 run, 812 passed (no Domain change was needed).
- Application: 597 run, 596 passed, 1 failed = ReservationIntegrityTests.ConcurrentBookingsSameChair_OneWins (booking race, loser message wording under load; passes 3 of 3 alone,
  fpg-floor-flaky-recheck.log; the code path was not touched). New/replaced: ChairedSeatingPathTests 14, ChairScenarioTests 11, MergedTableScenarioTests 4, ReservationHoldJobTests 5, ChairLifecycleTests +1 net.
- Api: 319 run, 315 passed; the 4 failures are the repository-locating tests run from an out-of-repo OutDir; the same tests pass in-repo (5/5, fpg-floor-api-inrepo-checks.log). +3 new (FloorSeatingApiTests).
- Client.Tests 480/480 passed. Desktop.Tests (Tables|Reservation|Settings|Admin filter) 107 run, 106 passed, 1 skipped. No Desktop/Client test was added or changed.
