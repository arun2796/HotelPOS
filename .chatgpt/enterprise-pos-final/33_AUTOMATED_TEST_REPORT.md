# 33 Automated Test Report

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
