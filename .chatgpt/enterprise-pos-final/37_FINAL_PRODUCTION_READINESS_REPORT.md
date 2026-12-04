# 37 Final Production Readiness Report

Date 2026-12-04. Code under review: `feature/final-production-gap-closure` @ 221e23b (wave 1 merged). This report gives **four separate verdicts**. It contains no percentage and no phase or test count used as a score:
counts appear only as the record of what ran. Compiling code and a green suite are not production readiness (spec §35). Statuses behind each gate: 03 (150 defect rows), 13 (106 requirement IDs), 08 (77 scenarios), 15 (devices), 25 (performance), 36 (release).

## What was and was not physically checked (exact)
Performed: five automated suites on the developer laptop against real PostgreSQL (Domain 813, Application 633, Api 338, Client 485, Desktop 716 + 2 skipped, 0 failed, build 0 errors); WPF render/layout tests and about 18 screenshots looked at (Windows 11 laptop);
load runs on that laptop (5/15/30/50 simulated devices, loopback); the server installer driven in **Windows Sandbox** (a clean emulated Windows 11) for fresh install, re-run, leftover cluster and port-in-use; migrations applied to a **scratch copy of the local dev database**;
one Android **emulator** (API 34) operated through sign-in, tables, builder, send and kitchen accept at four viewports. **Not performed by anyone:** any thermal printer or cash drawer, any real Android phone or tablet, a second physical Windows terminal, a real Wi-Fi/LAN
run, internet-down test, a clean real PC, the client's Windows 10 laptop, a restart of a live server under load, a soak run, an upgrade of a real client database, any UAT with restaurant staff. The 2 skipped Desktop tests (live API end-to-end, live screenshot flow) were not run.

---
## Verdict 1: Development readiness: **READY**
Meaning: the code base is complete enough, tested enough and documented enough for the team to keep building, integrate wave 2 and run the remaining verification.

Gates met:
- Build 0 errors; all five suites pass on the merged branch with the counts above; no assertion weakened, no test deleted (p19 notes; owner-decision test changes are listed in the fpg notes).
- All 150 defect rows reconciled: 111 verified by automated tests, 28 coded but unverified, 7 partial, 3 owner decisions, 1 blocked (03). All 7 P0 rows are IMPLEMENTED AND VERIFIED.
- Money paths under test with named tests: gap-free invoice numbers (also under 8 load runs, 0 gaps/duplicates), refunds across shifts/day-end, mixed payments, shift attribution, historical documents frozen, payment never confirms food collection (BD-04b).
- Migrations Phase32-49 apply to empty databases (every test) and to a copy of a development database with money/invoice facts identical, Down path and restore proven (fpg-migration).
- Security re-validation done against current source: device credentials enforced on HTTP and hub when switched on (tested in both modes), pickup ownership, permission-based authorization at every route, logging scan, TLS/Android network config (fpg-security).

Gates open (do not block development): wave 2 code fixes not yet merged (pending); CI run result not observed (pending); 28 rows lack a test (list in 03); developer DB passwords still in git history (owner action).

## Verdict 2: Controlled client-test readiness: **READY WITH CONDITIONS (supervised, test data only)**
Meaning: the owner/developer can put the software in front of the client for a supervised trial with the developer reachable, test or throwaway data, and no reliance on it for real takings.

Gates met:
- Installers 0.2.1 exist; the sandbox proved fresh install, second run, leftover cluster cleanup and port-in-use fallback on a clean Windows 11 on battery (36). The two failures the client reported are explained (A reproduced and fixed) or handled (B, not reproduced).
- A debug-signed APK exists and its operating path was spot-checked on one emulator.
- Every ordering, kitchen, billing, shift and day-end rule has automated tests (08: 67 of 77 scenarios automated, 5 partial, 5 manual).

Gates open (conditions):
- **The installers and APK predate wave 1** (BD-04b, BD-29/30, over-tender rule, device-secret on every call) and wave 2; rebuild from the release commit and re-run the sandbox install before the next hand-off (36 section 2).
- Error B on the client's Windows 10 laptop is unexplained; the 0.2.1 client installer was never run; installers are unsigned (SmartScreen warning); 7-day trial licence; Wi-Fi profile must be Private.
- No real phone, tablet, printer or second terminal has ever run the build. Expect to find device-level defects (Android layout at small phones, keyboard, back button, printing).
- Do not flip `Security.DeviceCredentialsEnforced` for the trial (older terminals would be refused).

## Verdict 3: UAT readiness: **NOT YET READY**
Meaning: the software can be handed to restaurant staff for the full-day acceptance run in 35.

Gates met: the UAT script exists (35); automated scenario coverage as above; migration trial on a copy; clean-PC install proven in a sandbox.

Gates open (all must be closed first):
1. Wave 2 merged and its tests green (waiter table cards for paid orders with outstanding food; waitlist promote buttons) - pending.
2. Windows UI verification (real DPI cells, touch, maximize) and Android UI verification (the 9 viewports, keyboard, back, font scale) - pending; only 11 of 35 Windows cells and 4 emulator viewports have any evidence (15).
3. Release candidate rebuilt from the release commit, full suite re-run on it, installer re-verified in a clean machine (36).
4. Hardware available: at least two thermal printers, a cash drawer, three Android phones, one tablet, a second Windows terminal, a Wi-Fi router.
5. Owner decisions that change behaviour under test: D1 cash over-tender rule, BD-17 (no Android cashier), BD-04b confirmation already given; CA items BD-10/11/12/14/15 may wait but must be known.
6. Performance: re-run on the release candidate (pending); three known misses (25 section 7) accepted or fixed.

## Verdict 4: Production readiness: **NOT READY**
Meaning: safe to run a real venue's takings on it.

Gates met: none of the production gates is fully met. Partially met: automated correctness of money paths; clean-install behaviour in a sandbox; migrations on a scratch copy; security code paths (device enforcement exists but is OFF).

Gates open:
- Owner UAT approval of a full multi-device business day (35): not run.
- Physical thermal printing, cash drawer, and printer failure handling: never run on hardware (03 PRN-001/003/004/005/006 are code only).
- Real Android devices and real Windows 10/11 client machines: never run; Windows 125/150/175/200 % scales, touch, maximize unverified.
- Network failure behaviour on a real LAN (internet down, Wi-Fi drop, server and database restart under load): never run; the two live Desktop E2E tests are skipped.
- Soak/multi-hour run, real LAN, post-wave-1 performance: not run; three PF2 misses open (throughput 27-29 vs 43 bills/s, finalize p95 1.08 s at 50 flat out, burst-50 cold 0.95 s).
- Release artefacts: Android release keystore and signed APK (owner), Authenticode signing, installers rebuilt from the release commit, clean real-PC install.
- Real client data: migrations on a copy of the real database; `Cash.AttributionCutoverUtc` set to the deploy time; backup and restore drill.
- Security actions that only the owner can take: rotate the two leaked developer PostgreSQL passwords (still in reachable git history, values masked in fpg-security-notes), enable GitHub secret scanning and push protection, apply branch protection with the three required checks, then decide the device-enforcement flip when `credential-readiness` says ready. Nothing was rotated, rewritten or changed on GitHub.
- Accountant (CA) confirmations: BD-10 invoice number at finalize and void keeps the number, BD-11 calendar vs financial-year reset, BD-12 split rounding, BD-14 inter-state/IGST, BD-15 packaging charge tax; refunds after a closed GST period (allowed, posted to the refund day) need the CA's agreement.
- Owner confirmation of D1 (cash above the balance needs the tendered amount), BD-17, cash refund bigger than the drawer (warn only).
- Unverified rows that touch money or the floor under real use: 28 IMPLEMENTED BUT NOT VERIFIED rows (03), 7 partial (multi-table reservations, importer read-back, PERF-001, Android PDF "printed", UI polish), SEC-013 blocked on the keystore.
- Open product findings needing a decision (p19/fpg notes, not defects with IDs): "picked by me" list is unreachable with default roles; approval tokens and failure counters are in memory (lost on restart, not shared by two API instances); a closed GST period no longer refuses refunds; import-undo of a created dish keeps its stock count; chair wording differs between chip and picker.

## One-line summary
Development: READY. Controlled client test: READY WITH CONDITIONS. UAT: NOT YET READY. Production: NOT READY.

**pending: wave 2 / UI verification / performance + soak / release builds / CI** - when these land, only the gates named above may move; this report must be re-issued with their cited evidence, not edited by assumption.
