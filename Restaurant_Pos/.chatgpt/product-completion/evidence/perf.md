# Perf evidence (2026-12-05, branch fep/perf)

Measured only where stated; no live API/DB load test was run.

| Path | Before | After | How measured |
|---|---|---|---|
| Waiter table page, table with a bill (initial load) | 549 ms, 4 calls, 1 in flight | 264 ms, 5 calls, 3 in flight | bUnit `Details_TableWithBill_LoadsInThreeRoundTrips_NotFive`, fake handler with 80 ms per call; before = same test against the old `TableDetailsPage.razor` (bcf6ec2), `HOTELPOS_PERF_LOG` output |
| Desktop device-secret read per API call (`DpapiSecureStore.Load`) | 0.996 ms/call (exists + read + DPAPI unprotect) | 0.362 ms/call (one file stat) | PowerShell loop, 2000 iterations; loop overhead is included in both numbers |
| Android device credential per API call (2 SecureStorage/Keystore reads) | not measured (no device) | in-memory after the first read | unit test `CachingSecureTokenStoreTests` (1 inner read for 5 gets) |
| Desktop billing queue / cashier workspace / active orders hub bursts | one full reload per event | one coalesced reload per 250 ms burst (RefreshCoordinator) | not measured (shared coordinator tested earlier) |

Already in place before this pass: 250 ms RefreshCoordinator on all waiter pages and the desktop table map, and a menu cache in `WaiterApi` with version revalidation plus on-device copy and stock patches.
