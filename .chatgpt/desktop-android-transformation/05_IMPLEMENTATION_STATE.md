# 05 Implementation State
- **Updated:** 2026-12-01 · **Branch:** `feature/desktop-android-transformation` (from `main` @ `8a758a1`)
- **Phase 1:** done, committed (`ef87a2b`). **Phase 2:** AUTOMATED TEST VERIFIED (see 13), commit follows.
- **Next:** Phase 3 — security & production hardening (verify each prompt §10 finding against source first; add CI workflow; investigate FLK-1).

## Verified results to date → `13_REGRESSION_TEST_REPORT.md`
Baseline: Domain 448, Client 268, Application 351, Desktop 508 (+2 skipped), Api 265/267 (BL-1/BL-2). After Phase 2: Client 268/268, Api 262/263 (FLK-1), Android Debug build 0/0, Desktop builds.
Not yet re-run after Phase 2: Domain, Application (no dependency on removed code), Desktop tests.

## Assumptions
1. Baseline failures are documented, not hidden; BL-1/BL-2 fixed in tests only (no product change).
2. `/api/auth/web/*` removed with the browser host (no Android/Desktop caller).
3. Historical `docs/phases/*` left untouched (explicitly marked historical in `docs/01-architecture.md`).
4. Hardware (printer, physical devices, clean VM) unavailable → pending/BLOCKED.
