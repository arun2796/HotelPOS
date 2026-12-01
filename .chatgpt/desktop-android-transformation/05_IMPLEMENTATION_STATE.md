# 05 Implementation State
- **Updated:** 2026-12-01 · **Branch:** `feature/desktop-android-transformation` (from `main` @ `8a758a1`) · **No commits made yet by this effort**
- **Current phase:** 1 baseline recorded — **BUILD VERIFIED / AUTOMATED TEST VERIFIED (with 2 known failures BL-1, BL-2)**; next: Phase 2

## Baseline @ `8a758a1` (Debug, local PostgreSQL via `HOTELPOS_TEST_POSTGRES`) — see 13
| Suite | Result |
|---|---|
| Domain.Tests | 448/448 pass |
| Client.Tests | 268/268 pass |
| Api.Tests (isolated run) | 265 pass / **2 fail** (BL-1, BL-2) |
| Api.Tests inside parallel `dotnet test HotelPOS.sln` | 44 fail — contention with other suites (not reproduced in isolation) |
| Application.Tests | 351/351 pass |
| Desktop.Tests | 508 pass, 2 skipped (fresh build) |

## Baseline defects (pre-existing, not caused by this effort)
- **BL-1** `TableChairOrderAcceptanceTests.Acceptance_ChairPartyFlow…` expects `KotHeader` "Table A - Chairs 1,3 - Order #n" but `/api/print/kot` now returns "Table A - Bill A - Chairs 1,3 - Order #n - <waiter>" (HPOS-F009 changed documents; test stale). Note `KitchenTicketDto.KotHeader` (`KitchenTickets.cs:175`) still uses the older format without the bill letter → two header formats; unify in Phase 7.
- **BL-2** `FullBusinessDayScenarioTests.ScenarioH…` `POST /api/day-end` returns 422 (expected 200) — cause unknown (test only runs this branch when `pg_dump`/`pg_restore` are found; suspect backup step or unresolved blocking item). Investigate in Phase 8.

## Assumptions
1. Web removal proceeds only after baseline is recorded; baseline failures are documented, not hidden.
2. `/api/auth/web/*` is removed with the browser host (no Android/Desktop caller).
3. Hardware (printer, physical Android devices, clean VM) is unavailable → stays BLOCKED/pending.
