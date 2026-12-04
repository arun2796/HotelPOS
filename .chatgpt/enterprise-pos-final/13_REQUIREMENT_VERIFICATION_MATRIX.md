# 13 Requirement Verification Matrix

Every owner requirement ID of `04_BUSINESS_REQUIREMENTS_MATRIX.md` (the condensed master prompt) mapped to its implementation, the evidence, and a status. Reconciled 2026-12-04
on `feature/final-production-gap-closure` @ 221e23b, results merged to main @ 9f5c82c; gate: build 0 errors, Domain 813, Application 633, Api 338, Client 485, Desktop 716 (+2 skipped), 0 failed (`evidence/fpg-gate-progress.txt`); later results (wave 2, UI verification, performance, 0.3.0, CI green on 9f5c82c) are merged in the last section.

Status vocabulary is the one of 03: IMPLEMENTED AND VERIFIED (automated test cited), IMPLEMENTED BUT NOT VERIFIED, PARTIALLY IMPLEMENTED (the evidence column says which part is missing:
built-but-untested parts count as missing evidence), NOT IMPLEMENTED, BLOCKED, OWNER DECISION REQUIRED, NOT APPLICABLE. "VERIFIED" here is automated only: no physical device, printer, multi-device
or UAT evidence exists for any row except the emulator/sandbox runs named in 15 and 36. Test counts are not evidence (SC3); only the named tests are.
Scenario-level proof is in `08_RESTAURANT_SCENARIO_MATRIX.md`; defect-level in 03.

**Counts:** 106 requirement IDs - IMPLEMENTED AND VERIFIED 69, IMPLEMENTED BUT NOT VERIFIED 13, PARTIALLY IMPLEMENTED 23, OWNER DECISION REQUIRED 1, NOT IMPLEMENTED 0, BLOCKED 0, NOT APPLICABLE 0.

| ID | Requirement (short) | Implementation | Evidence | Status |
|---|---|---|---|---|
| G1 | Two apps only (WPF + MAUI Blazor Hybrid) | `HotelPOS.Desktop`, `HotelPOS.Android` + shared Razor `HotelPOS.Client.Shared` | no test asserts the absence of a PWA/browser POS | IMPLEMENTED BUT NOT VERIFIED |
| G2 | Keep ASP.NET Core 10, PostgreSQL, EF, CQRS, JWT, SignalR, ESC/POS, licensing | unchanged stack | all five suites run on real PostgreSQL + in-process API | IMPLEMENTED AND VERIFIED |
| G3 | No rebuild, no feature removal | additive phases | regression gate green; assertion changes listed in 33 (a), p19 notes | IMPLEMENTED AND VERIFIED |
| G4 | LAN server is the source of truth; no internet for core operations | server owns stock, chairs, totals | server-side rules tested; the real internet-down / LAN-up run is a UAT item (35 section J) | IMPLEMENTED BUT NOT VERIFIED |
| G5 | Separate concepts, no overloaded status | Chair, OrderChair, TableGroup, KitchenOrder, Bill, Payment, CashShift, StockMovement, PrintLog | `TransitionMatrixTests`, `TableOccupancyTests`, `TableGroupTests` | IMPLEMENTED AND VERIFIED |
| G6 | Do not weaken authorization or valid assertions | - | p19 notes: no assertion deleted or weakened; owner-decision changes listed in fpg notes and 33 | IMPLEMENTED AND VERIFIED |
| G7 | Never silently modify historical financial records | snapshots, adjustments | `HistoricalDocumentTests`, `MoneyScenarioTests` (closed Z report unchanged), `PeriodCloseTests` | IMPLEMENTED AND VERIFIED |
| G8 | Backward-compatible safe migrations | Phase37..Phase49 | `MigrationBackfillTests`, `DeviceSecretMigrationTests`; fpg-migration: 19 migrations on a copy of the dev DB, 34/34 checks, Down path and restore proven; not a real client DB | IMPLEMENTED AND VERIFIED |
| G9 | Branch + docs location | branch exists, docs in this folder | git history | IMPLEMENTED AND VERIFIED |
| G10 | Ambiguity -> default + 38 | BD-01..BD-32 | 38 | IMPLEMENTED AND VERIFIED |
| G11 | Per-phase discipline (inspect, test, regress, evidence) | Phases 1-6 followed it; Phases 7-18 were coded without tests (code-only mode) and tested in 19-20 | 33, 32 | PARTIALLY IMPLEMENTED |
| TC1 | One table, independent groups | SeatParty, OrderChairs, bill letters | `ChairScenarioTests.OneTable_ThreeIndependentCustomerGroups`; Api `TableBillLetterChairSeatingTests` | IMPLEMENTED AND VERIFIED |
| TC2 | Occupied chairs not selectable | chair picker + server check | `ChairScenarioTests.OccupiedChairs_CannotBeReused`, `FreeChairs_RemainSelectable...` | IMPLEMENTED AND VERIFIED |
| TC3 | Floor shows chair/group identity; no cross-customer redirect | TableCard, chair chips | Client `Details_TappingAnotherGroupsChair_ShowsWhoseBillItIs_AndOpensNothing`; Desktop `ChairGroupsTests` | IMPLEMENTED AND VERIFIED |
| TC4 | Chair identity = physical id | `Chairs`, `ChairId` | `ChairResumeTests`, `ChairChangeTests` | IMPLEMENTED AND VERIFIED |
| TC5 | Concurrent allocation impossible (DB) | table row lock + constraints | `SeatingConcurrencyTests` (4), `ChairScenarioTests.ConcurrentSelectionOfTheSameChair_OneWins_...` | IMPLEMENTED AND VERIFIED |
| TC6 | Paying A releases only A's chairs per policy | PaidSeated, explicit Departed (BD-29) | `ChairLifecycleTests.PayingGroupA_...`, `ChairScenarioTests.PartialDeparture_...` | IMPLEMENTED AND VERIFIED |
| TC7 | Seating scenario list (join, change, early leave, add chairs, move, separate/combined bills, leave without ordering, pay and stay, cleaning, out of service, reservation, held, abandoned) | see 08 S-SEAT | `ChairChangeTests`, `ChairedSeatingPathTests`, `DraftHoldTests`, `ChairScenarioTests` | IMPLEMENTED AND VERIFIED |
| TC8 | Payment distinct from departure | BD-29 | `ChairScenarioTests.PaidCustomers_RemainSeated_NoTimerFreesThem_OnlyDepartedDoes`; Api `FloorSeatingApiTests.TheApiHost_HasNoTimerThatReleasesPaidChairs` | IMPLEMENTED AND VERIFIED |
| MT1 | Ten guests T01+T02: one order, one bill, chairs on both | TableGroup | `MergedTableScenarioTests.OwnerScenario_TenGuestsOnT01AndT02_...` (join to Departed, cash + card, one bill, report counts 1) | IMPLEMENTED AND VERIFIED |
| MT2 | Opening T02 leads to the party order | `JoinedTableOrderTests` | `OpeningMemberTable_ReturnsThePrimaryOrder_...` | IMPLEMENTED AND VERIFIED |
| MT3 | Floor map keeps tables, shows link, counts once | tile `JoinBadge`, group chairs | `JoinedTableFloorTests` (4); Client `TableCard_JoinedTable_...`; Desktop `Tile_OfJoinedTables_...`. Not eye-checked | IMPLEMENTED AND VERIFIED |
| MT4 | Cross-table chair identity T01-C1 | `ChairLifecycle.ResolveAndOccupyAsync` | `JoinedTableOrderTests`; Client `ChairPicker_JoinedGroup_...` | IMPLEMENTED AND VERIFIED |
| MT5 | Per-item serving location | `OrderItem.ServingTableId` | `KotLinesCarryServingTable_OneTicketForBothTables`; Desktop `Kot_GroupsTheDishesByTheTableTheyAreServedAt` | IMPLEMENTED AND VERIFIED |
| MT6 | Merge case list | `TableGroup` rules | `TableGroupCommandTests.JoinScenarios` (15 rows) | IMPLEMENTED AND VERIFIED |
| MT7 | No silent merge of unrelated customers; consolidation = preview + confirm | `ConsolidateOrdersCommand` | `ConsolidationTests` (8), `MergedTableScenarioTests.AnUnrelatedCustomersOrder_IsRejected_...` | IMPLEMENTED AND VERIFIED |
| MT8 | Unmerge only when safe; tables return to independent | `RemoveTableFromGroup`, `ReleaseCompanionsAsync` | `JoinedTableFloorTests`, `JoinedTableSettlementTests` | IMPLEMENTED AND VERIFIED |
| MT9 | One rule set for merge/join/move | adapters over the group commands | `TableGroupCommandTests`, `MergeOrdersTests` (wrapper) | IMPLEMENTED AND VERIFIED |
| AO1 | Same visit, many batches, only new items to the kitchen | append batches | `AdditionalOrderingRecoveryTests` (Idli+Dosa -> Dosas -> Coffee), `ThreeAppends_ProduceKot001_002_003_...` | IMPLEMENTED AND VERIFIED |
| AO2 | Ordering workspace shows existing vs new, one Add More Items | `OrderWorkspace` presenter | Client `WaiterOrderWorkspaceScreensTests`; Desktop `OrderWorkspaceTests` | IMPLEMENTED AND VERIFIED |
| AO3 | Append rules by state | `AppendRulesTests` | `AppendRulesTests` (14), Api `OrderAppendRulesApiTests`, `OrderAndBillingRoutesApiTests` | IMPLEMENTED AND VERIFIED |
| AO4 | Ownership + concurrency | edit lock, row versions | Phase 6 concurrency matrix (33 P6 Task 7), `AdditionalOrderingRecoveryTests`. Two cases (`AppendAndCancelAtOnce...`, `AppendAndRequestBillAtOnce...`) were never seen red (33) | IMPLEMENTED AND VERIFIED |
| AO5 | Durable idempotency | `OrderBatchKeys`, `Order.IdempotencyKey` | `AppendRetriedAfterALaterAppendCommitted_...`, `CreateRetriedAfterRestart_WithTheSameKey_...`; a real process kill during COMMIT not exercised (fpg-kitchen) | IMPLEMENTED AND VERIFIED |
| DR1 | Independent drafts per group/table/join/takeaway/delivery/order/user | `DraftKey` | Client `DraftIdentityTests` (12), Desktop `DraftIdentityTests` | IMPLEMENTED AND VERIFIED |
| DR2 | Distinguish local/held/submitted/pending-uncertain | draft statuses | Client `WaiterPendingDraftScreensTests`, Desktop `PendingDraftTests` | IMPLEMENTED AND VERIFIED |
| DR3 | Drafts survive navigation/restart/network loss; never shown to the next user or party | stores + `OccupancyStamp` | `WaiterStaleDraftScreensTests`, `StaleDraftTests`, `OccupancyStampTests`. Real app kill/restart on a device not run | IMPLEMENTED AND VERIFIED |
| WT1 | Waiter flow sign-in to bill request | Android + Desktop | piecewise: `WaiterHomeTests`, `WaiterScreensTests*`, `OrderBuilderTests`; Api `StaffClientFlowTests`. No end-to-end UI run on a device | IMPLEMENTED AND VERIFIED |
| WT2 | Waiter dashboard sections | Desktop waiter home, Android `HomePage` | Desktop `WaiterHomeTests` (groups, kitchen, ready, held, free tables, drafts, pickup history); Client `WaiterHomePageTests`. My-tables cards keep a paid order while food is open or chairs are held (Application `WaiterTableCardsAfterPaymentTests` 7; `fpg-wave2-notes.md`) | IMPLEMENTED AND VERIFIED |
| WT3 | Fast ordering | search, Frequent/Favourites, windowed menu, portions, notes, parcel | Desktop `FrequentChipTests`, `OrderBuilderPortionTests`; Client `FavouritesTests`, `PortionComposerTests`, `WaiterScreensTests.WindowedMenu` | IMPLEMENTED AND VERIFIED |
| WT4 | Per-ticket pickup; live ready | `PickupPolicy`, per-ticket confirm | `KitchenPickupOwnershipApiTests`, `SettleKitchenMatrixTests`; Client `Details_ConfirmPickup_...`; Desktop `WaiterHomeTests.ConfirmPickup...` | IMPLEMENTED AND VERIFIED |
| WT5 | Bill request per group; waiter has no payment capability | request-bill, capabilities | `CapabilitiesApiTests`, `PrePaymentBillingAndIdempotencyApiTests` | IMPLEMENTED AND VERIFIED |
| KT1 | New -> Accept -> Preparing -> Ready -> pickup -> Picked | state machine 07 | `TransitionMatrixTests`, `Accept_StartsPreparingAtOnce_...` | IMPLEMENTED AND VERIFIED |
| KT2 | KDS columns and ticket fields | KDS (WPF), kitchen board (Android) | Desktop `KitchenDisplayViewModelTests`, Client `KitchenBoardTests`, `KitchenNotesTests`; delayed flash on Desktop untested | IMPLEMENTED AND VERIFIED |
| KT3 | Kitchen scenario list | - | covered: append batch, multi-station, partial/out-of-order, recall, cancel before/during prep, waste (`KitchenFlowTests`, `ScenarioC...`); NOT covered: station disconnect/restart, kitchen out-of-stock mid-service on a real station | PARTIALLY IMPLEMENTED |
| KT4 | Kitchen roles | permissions | `KitchenPickupOwnershipApiTests`, `AdminSession_IsReadOnlyMonitoring_...`, `AuthorizationMatrixTests` | IMPLEMENTED AND VERIFIED |
| KT5 | KOT per station, amendments, reprints distinguished, immutable original | `KotAmendment` template, header snapshot | `KitchenPhase8Tests`, `PrintLogTests`, `TemplateTests`; no printer | IMPLEMENTED BUT NOT VERIFIED |
| CA1 | Cashier actions and destinations | Cashier workspace tabs | `CashierWorkspaceTabsTests` (12) | IMPLEMENTED AND VERIFIED |
| CA2 | Direct orders by the cashier, same rules | cashier order paths | `CashierMoneyFlowTests` (direct takeaway, held, existing table customer adds food) | IMPLEMENTED AND VERIFIED |
| CA3 | Three-pane layout, adapts to small laptops | stacked layout < 1200, scroll host | `CashierWorkspaceLayoutTests`, `CashierWorkspaceViewModelTests`; p20 eye-check of 8 cashier shots (defects found and fixed) | IMPLEMENTED AND VERIFIED |
| CA4 | Cashier scenarios | - | covered: claim + second cashier (`BILL_CLAIMED`), held, split, combined, over-tender, retry, receipt failure (`CashierMoneyFlowTests`, `PaymentRetryAndReceiptApiTests`); NOT covered: claim expiry, claim owner disconnect | PARTIALLY IMPLEMENTED |
| BL1 | Server computes all totals | `BillCalculator` | Domain `BillCalculatorTests`, `BillCalculatorInvariantTests`; `PaymentFlowTests` worked GST example | IMPLEMENTED AND VERIFIED |
| BL2 | Bill vs invoice; snapshot at issue | `FinalizedAt`, seller snapshot | `HistoricalDocumentTests`, `BillPhase10Tests`. Invoice timing (BD-10/11) awaits the CA | IMPLEMENTED AND VERIFIED |
| BL3 | Splits reconcile exactly | split by quantity/line/chair | `BillSplitTests`, `PaymentFlowTests`, Api `SplitBillApiTests`, `ASplitDiscountedOrder_PaidInPartsAndThreeWays_AndRefunded_...` | IMPLEMENTED AND VERIFIED |
| BL4 | Reopen rules, kitchen state from tickets | reopen needs reason + approval | `BillingTests.Reopen...`, BD-04b tests | IMPLEMENTED AND VERIFIED |
| BL5 | Payment ok, print failed: no second charge | receipt print status | `APrinterThatFailsAfterPayment_StillShowsPaid_...`, `PaymentRetryAndReceiptApiTests` | IMPLEMENTED AND VERIFIED |
| PS1 | Payment methods; manual vs verified gateway | `VerificationStatus` | `PaymentFlowTests` (gateway verification). No real gateway | IMPLEMENTED AND VERIFIED |
| PS2 | Shift features (float, collections, refunds, pay-in/out, vouchers, denominations, variance, handover, close, force close) | Cash module | `ShiftTests`, `CashShiftPhase10Tests`, `CashViewModelTests`, `ShiftReconciliationViewModelTests`; till-voucher UI not separately evidenced | PARTIALLY IMPLEMENTED |
| PS3 | Shift required for every method; explicit attribution | BD-06/07 | `ShiftTests.CashWithoutAShift..._AndSoIsCard_...`, `TwoTerminalsPayingAtOnce` | IMPLEMENTED AND VERIFIED |
| PS4 | Cash worked example = 6400 | expected-cash formula | `ShiftTests.ExpectedCash_AfterAFullCashRefund...` (6400 example) | IMPLEMENTED AND VERIFIED |
| PS5 | Shift/payment exception list | - | covered: refund in later shift, after day-end, payment during shift close, duplicate refund retry, shortage (`MoneyScenarioTests`); partial: server restart mid-payment (`ScenarioE...` only), trading past midnight (`ReportTests.DayOf...`); NOT covered: terminal change with open shift on a real LAN | PARTIALLY IMPLEMENTED |
| ST1 | Independent portions, 1 count per portion default | `MenuItemPortion` | `MenuPortionTests`, `PortionOrderTests`, Domain `MenuItemPortionTests` | IMPLEMENTED AND VERIFIED |
| ST2 | Live stock, all devices see server qty | stock ledger + `StockChanged` | Api `StockAcceptanceApiTests.TheClientsScenario_IdliBiryaniGrill_AllFiveRolesSeeTheSameCounts_...` | IMPLEMENTED AND VERIFIED |
| ST3 | Deduct once at commit | `OrderStock` | `StockRulesTests` (draft takes none; append takes new qty only) | IMPLEMENTED AND VERIFIED |
| ST4 | No overselling | row-level reservation | `StockRaceApiTests.FourteenCaptainsRacingForNinePortions_NeverOversell...` | IMPLEMENTED AND VERIFIED |
| ST5 | Cancel/waste/return distinguished | ledger types | `KitchenFlowTests` (PreparedCancelled, Waste) | IMPLEMENTED AND VERIFIED |
| ST6 | Excel import/export consistent | template + importer | `ImportTests` (template, undo, re-import). Importer does not read back Parent category / Image file (03 STK-012) | PARTIALLY IMPLEMENTED |
| RL1 | Admin | permissions + modules | `NavigationGroupTests`, `RolePermissionMap` tests | IMPLEMENTED AND VERIFIED |
| RL2 | Manager | permissions + modules | `AuthorizationMatrixTests` | IMPLEMENTED AND VERIFIED |
| RL3 | Cashier | permissions + workspace | `AuthorizationMatrixTests`, `CashierWorkspaceTabsTests` | IMPLEMENTED AND VERIFIED |
| RL4 | Waiter | permissions + Android/Desktop | `AuthorizationMatrixTests`, `ShellModeAndBackTests` | IMPLEMENTED AND VERIFIED |
| RL5 | Kitchen | permissions + board | `AuthorizationMatrixTests`, `KitchenBoardTests` | IMPLEMENTED AND VERIFIED |
| RL6 | Enforce at API and domain, not navigation | policies, capabilities | `AuthorizationMatrixTests` (every cell over HTTP), `ControllerAuthorizationAnnotationTests`, `CapabilitiesApiTests`, `ApprovalBindingAndClaimsApiTests`; hub group move on revocation, 30 s cache expiry untested; device enforcement OFF by default (SEC-001) | PARTIALLY IMPLEMENTED |
| UX1 | Audit every journey | audits 21, 22 | docs 21, 22, p20 visual notes (7 defects found, fixed) | PARTIALLY IMPLEMENTED |
| UX2 | Desktop sidebar | adaptive 232/68 | `Sidebar_AutoCollapsesBelow1440`, `ShellTests`; p20 rail shots | IMPLEMENTED AND VERIFIED |
| UX3 | Top bar | breadcrumb, business date, shift | only search-shrink tested; Windows verification eye-checked the top bar (`fpg-uiwin-notes.md`) | IMPLEMENTED BUT NOT VERIFIED |
| UX4 | Footer/status bar | one status indicator | no test; p20 eyeballed | IMPLEMENTED BUT NOT VERIFIED |
| UX5 | Content: headers, grids, states | PageHeader, DataPage | partial (03 UIX-009/010/011) | PARTIALLY IMPLEMENTED |
| UX6 | Android phone | bottom nav, sheets, sticky cart | emulator at 360x640, 393x852, 412x915 and 852x393 (`fpg-uiandroid-notes.md`); no automated layout test | IMPLEMENTED BUT NOT VERIFIED |
| UX7 | Android tablet | rail, two-pane | emulator spot-check 600x960, 800x1280, 1280x800 builder only, then chair-picker compaction at 1280x800 (`fpg-uiandroid-notes.md`) | IMPLEMENTED BUT NOT VERIFIED |
| UX8 | Kitchen tablet | large cards, high contrast | `KitchenUncollectedAndMotionTests`; no tablet run | IMPLEMENTED BUT NOT VERIFIED |
| UX9 | Shared design system, 12 states, light + dark | `Tokens.xaml`, `tokens.css`, `StatusChip` | `StatusChipTests` (28), `StatusStatesTests`, `ThemeTokenContractTests` (WCAG contrast), p20 dark shots | IMPLEMENTED AND VERIFIED |
| UX10 | Windows matrix (7 sizes x 5 scales) | - | 34: 11 of 35 cells automated render-pass; the FinalWin harness (real off-screen Window, 7 sizes at 96-192 dpi, `fpg-uiwin-notes.md`) added 1920x1080 at 175 % and 200 %, rail tooltips, focus walk and cashier Finalize/Void/Pay visible at 960x600, 1024x768, 1093x614; D6-D10 open; maximize, touch and real monitors not done | PARTIALLY IMPLEMENTED |
| UX11 | Android matrix (9 viewports) | - | none automated; 6 viewports plus rotation, keyboard, font scale, dark, notes, notifications, logout, drafts and resume checked on one emulator after 5 fixes (`fpg-uiandroid-notes.md`); open: phone landscape scrolling, Send behind the keyboard; physical devices PENDING | IMPLEMENTED BUT NOT VERIFIED |
| PF1 | Baseline before optimising | `tools/HotelPOS.LoadTest` | 24, `evidence/perf/baseline-*` | IMPLEMENTED AND VERIFIED |
| PF2 | Targets | - | 25 sections 3 and 8.6: server-side p95 met at realistic pace; NOT met: throughput 27-29 vs 43 bills/s, cold-burst request bill 888 ms, first Excel export 4.5 s; finalize p95 at 50 flat out 741-801 ms borderline; UI-thread and Android targets not measured | PARTIALLY IMPLEMENTED |
| PF3 | Backend optimisation | settings snapshot, query shape, counter lock | 25 (PERF-001 partly), pcg-secperf | PARTIALLY IMPLEMENTED |
| PF4 | Desktop performance | coalescing, virtualisation | `TableMapViewModelTests`; UI-thread stalls, start-up not measured | IMPLEMENTED BUT NOT VERIFIED |
| PF5 | Android performance | windowed menu, cache | `WaiterScreensTests.WindowedMenu` (builds fewer than 200 cards for 600 dishes); device start-up and WebView cost not measured | IMPLEMENTED BUT NOT VERIFIED |
| PF6 | Realtime: coalesce, gap, convergence | `RefreshCoordinator`, SyncMark | `ReconnectCoordinatorTests`, `TableMapViewModelTests`; multi-device convergence not run | PARTIALLY IMPLEMENTED |
| PF7 | Load profiles + soak | 4 profiles (5/15/30/50 devices), menus 200/500/1000 | 25 section 8: 5/15/30/50 profiles re-run on 0.3.0 and a 60-minute soak (24,132 bills, 0 errors, no leak signature, p95 drift +45 %); no multi-hour run, no real LAN, no 60/30 profile | PARTIALLY IMPLEMENTED |
| RC1 | No internet needed; clear disconnected state; no false confirmation | offline banner, pending identity | Client `OfflineBanner_*`, `Retry_WhenStillOffline_KeepsTheKeyAndTheRequest`; real internet-down / Wi-Fi drop not run | PARTIALLY IMPLEMENTED |
| RC2 | Failure list (Wi-Fi drop, SignalR down, restarts, lost response, duplicate, session expiry, lock expiry) | - | covered by tests: lost response + retry, host restart (`ScenarioE_ConcurrentBillRequests_AndHostRestart_...`), reconnect catch-up. The two live Desktop E2E tests that kill and restart a real API are SKIPPED by design (manual UAT 35 section K) | PARTIALLY IMPLEMENTED |
| RC3 | No duplicate order/KOT/stock/bill/invoice/payment/refund | idempotency stores | `PaymentRetryAndReceiptApiTests`, `AdditionalOrderingRecoveryTests`, `PaymentFlowTests` (gap-free, retry), `ScenarioE...` | IMPLEMENTED AND VERIFIED |
| RS1 | Reservation list | reservations + waitlist | `ReservationIntegrityTests`, `ReservationHoldJobTests`; multi-table bookings not built (BD-31); promotion is manual (BD-32), the promote button exists on Desktop and Android (`WaitlistPromotionViewModelTests`, `WaiterScreensTests.Waitlist`; `fpg-wave2-notes.md`); no waiting-list list/add screen | PARTIALLY IMPLEMENTED |
| PR1 | Printing and hardware | ESC/POS, PDF, drawer pulse, test print | `EscPosRendererTests`, `FlowDocumentRendererTests`, `PrintTests`, `PrinterSettingsViewModelTests`; no physical printer or drawer | IMPLEMENTED BUT NOT VERIFIED |
| PR2 | Print failure handling | queue, print log | `PrintLogTests`, `PrintQueueTests`, `APrinterThatFailsAfterPayment_...`; offline/no-paper/timeout not on hardware | IMPLEMENTED BUT NOT VERIFIED |
| RP1 | Report list | reports module | most reports tested (`ReportTests`, `GstReportTests`, `MoneyScenarioTests`); chair occupancy and table turnover reports not built | PARTIALLY IMPLEMENTED |
| RP2 | Joined orders once; reconcile; business date; exports match | - | `JoinedTableFloorTests` (counted once), `MoneyScenarioTests`, `ReportTests.DayOf...`, `ExportTests` | IMPLEMENTED AND VERIFIED |
| SE1 | Security revalidation against current source | fpg-security | `fpg-security-notes.md` (device credentials on HTTP and hub, pickup ownership, logging scan, TLS config); owner actions open: rotate two developer DB passwords, GitHub secret scanning, branch protection | OWNER DECISION REQUIRED |
| SE2 | No credentials in reports/logs; HTTPS where feasible; LAN exception documented | masked findings, `SensitiveLoggingScanTests`, `TransportSecurityConfigTests`, `StaticSecurityChecksTests` | docs/ops/02 section 6 | IMPLEMENTED AND VERIFIED |
| SC1 | Executable scenario matrix + 22-step full day | 08; `FullBusinessDayScenarioTests.ScenarioH...`, `MergedTableScenarioTests` | automated full day on one in-process server; the multi-device full business day is manual (35) | PARTIALLY IMPLEMENTED |
| SC2 | Scenario record columns | 08 | per-family tables, automated test name or manual/pending | PARTIALLY IMPLEMENTED |
| SC3 | Test layers | domain, application, PostgreSQL integration, API authz, concurrency, ViewModel, bUnit, render | missing layers: real MAUI app, device layout, soak, multi-device E2E | PARTIALLY IMPLEMENTED |
| AC1 | Acceptance gates (functionality, UI/UX, performance, security, release) | 37 | gates met and open listed per verdict in 37 | PARTIALLY IMPLEMENTED |
| AC2 | Release gates | 36, 37 | 0.3.0 installers built (unsigned) and debug-signed APK (36 sections 8-11); one fresh install Healthy in a sandbox; CI green on main 9f5c82c; production APK, Authenticode, real PC, upgrade, physical printers/devices, UAT not done | PARTIALLY IMPLEMENTED |
| AC3 | Final report with separate verdicts | `37_FINAL_PRODUCTION_READINESS_REPORT.md` | four verdicts, no percentage | IMPLEMENTED AND VERIFIED |

## Results merged after the reconciliation (2026-12-04, main @ 9f5c82c)
Wave 2, Windows and Android UI verification, performance + soak, 0.3.0 release builds and CI are merged into the rows above with cited evidence. Only WT2, RS1, UX3, UX6, UX7, UX10, UX11, PF2, PF7 and AC2 changed text; no row changed status, because
emulator, render-harness and sandbox evidence is not an automated test or a physical-device run. Evidence: `fpg-wave2-notes.md`, `fpg-uiwin-notes.md`, `fpg-uiandroid-notes.md`, 25 section 8, 36 sections 8-11, `fpg-cihang-notes.md`, `fpg-dupevents-notes.md`.
