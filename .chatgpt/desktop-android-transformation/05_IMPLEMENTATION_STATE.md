# 05 Implementation State
- **Updated:** 2026-12-02 · **Branch:** `feature/desktop-android-transformation` (from `main` @ `8a758a1`)
- **Phase 1** done (`ef87a2b`) · **Phase 2** done (`c9d8641`) · **Phase 3** implemented and automated-test verified (commit follows; CI workflow written but not run).
- **Phase 4** done (07). **Phase 5** implemented + automated-test verified for core screens (09, 13). **Next:** Phase 6 — Android adaptive UI (viewport matrix 360x640…1280x800 portrait/landscape, light/dark).

## Verified results → `13_REGRESSION_TEST_REPORT.md`
Baseline: Domain 448, Client 268, Application 351, Desktop 508 (+2 skipped), Api 265/267.
After Phase 3: Api 268/268 (x2), Client 290/290, Desktop 515 (+2 skipped), Android Debug build 0/0. Domain/Application not re-run (only a BillingTests subset) — rerun at the Phase 9 full regression.

## Assumptions
1. Baseline failures documented, not hidden; fixes so far touch tests (BL-1, BL-2, ENV-2) and product code only where a real defect was proven (SEC-1/2/3/6/7).
2. `/api/auth/web/*` removed with the browser host; historical `docs/phases/*` kept as history.
3. LAN http stays supported (product requirement: no internet/cert needed); off-LAN http is refused in the clients.
4. Hardware (printer, physical devices, clean VM) unavailable → pending/BLOCKED.
