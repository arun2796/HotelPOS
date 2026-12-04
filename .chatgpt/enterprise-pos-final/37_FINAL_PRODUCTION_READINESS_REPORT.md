# 37 Final Production Readiness Report

Date 2026-12-04, re-issued after wave 2, UI verification, performance, the 0.3.0 build and CI. Code under review: main @ 9f5c82c (PR #8 merged; CI green on main and on PR #8, run 47379506968). This report gives **four separate verdicts**. It contains no percentage and no phase or test count used as a score:
counts appear only as the record of what ran. Compiling code and a green suite are not production readiness (spec §35). Statuses behind each gate: 03 (152 defect rows), 13 (106 requirement IDs), 08 (77 scenarios), 15 (devices), 25 (performance), 33 (tests), 36 (release).

## What was and was not physically checked (exact)
Performed: automated suites on the developer laptop against real PostgreSQL (gate on 221e23b: Domain 813, Application 633, Api 338, Client 485, Desktop 716 + 2 skipped, 0 failed; later per-branch runs in 33 "Final runs": Application 640, Api 339 three times, Client 490, Desktop 732 + 2 skipped) and the same suites on GitHub Actions (Linux with PostgreSQL, Windows desktop, Android build, GitGuardian), green on main @ 9f5c82c;
WPF screens rendered in a real off-screen window at 7 sizes and DPIs and about 14 screenshots looked at (Windows 11 laptop, simulated DPI, no touch, no second monitor);
load and 60-minute soak runs on that laptop (5/15/30/50 simulated devices, loopback, 24,132 bills, 0 errors); the server installer driven in **Windows Sandbox** (a clean emulated Windows 11): 0.2.1 install, re-run, leftover cluster and port-in-use, and one fresh 0.3.0 install, Healthy;
migrations applied to a **scratch copy of the local dev database**; one Android **emulator** (API 34) driven through 6 viewports, rotation, keyboard, font scale, dark theme, notes to the kitchen, notifications, logout, drafts and resume.
**Not performed by anyone:** any thermal printer or cash drawer, any real Android phone or tablet, a second physical Windows terminal, a real Wi-Fi/LAN run, internet-down test, a clean real PC, the client's Windows 10 laptop, a restart of a live server under load, a run longer than one hour, an upgrade of a real client database, touch input or a real monitor at 125-200 %, any UAT with restaurant staff. The 2 skipped Desktop tests (live API end-to-end, live screenshot flow) were not run.

---
## Verdict 1: Development readiness: **READY**
Meaning: the code base is complete enough, tested enough and documented enough for the team to keep building and to run the remaining verification.

Gates met:
- Build 0 errors; the automated suites pass and CI is green on main @ 9f5c82c; no assertion weakened, no test deleted (owner-decision test changes are listed in the fpg notes; the two wave-2 test changes follow BD-29, `fpg-wave2-notes.md`).
- All 152 defect rows reconciled: 114 verified by automated tests, 27 coded but unverified, 7 partial, 3 owner decisions, 1 blocked (03). All 7 P0 rows are IMPLEMENTED AND VERIFIED. Two rows (RT-011 duplicate realtime delivery since Phase 12, RPT-011 CSV line endings) were found only by CI and are fixed with tests.
- Wave 2 merged and tested: waiter table cards keep a paid party while food is open or chairs are held; waitlist promote button on Desktop and Android (`fpg-wave2-notes.md`). No waiting-list list or add screen exists.
- Money paths under test with named tests: gap-free invoice numbers (also under every load run and the soak: 0 gaps, 0 duplicates, totals reconcile), refunds across shifts/day-end, mixed payments, shift attribution, historical documents frozen, payment never confirms food collection (BD-04b).
- Migrations Phase32-49 apply to empty databases (every test) and to a copy of a development database with money/invoice facts identical, Down path and restore proven (fpg-migration).
- Security re-validation done against current source (fpg-security); CI runs the NuGet vulnerability scan in all three jobs (SEC-012 verified).

Gates open (do not block development): 27 rows lack a test (list in 03); developer DB passwords still in git history (owner action); open UI defects D6-D10 (Windows) and two Android items (03, 15).

## Verdict 2: Controlled client-test readiness: **READY WITH CONDITIONS (supervised, test data only, using the 0.3.0 files)**
Meaning: the owner/developer can put the software in front of the client for a supervised trial with the developer reachable, test or throwaway data, and no reliance on it for real takings.

Gates met:
- 0.3.0 installers (Server `1F8112561F6C...44321E`, Client `03C505DCAFC7...6C2775`) and a debug-signed APK (`854C0C5F07FD...93BE10B`) exist in `C:\a-personal\release-0.3.0` (36 sections 8-11). One fresh install in Windows Sandbox (clean Windows 11, battery present, no VC++ runtime) finished and `/health` reported Healthy, apiVersion 0.3.0. The client's Error A is reproduced and fixed, Error B handled but not reproduced (36).
- The ordering, kitchen, billing, shift and day-end rules have automated tests (08: 67 of 77 scenarios automated, 5 partial, 5 manual); the emulator run found and fixed five Android defects before any client saw it.

Gates open (conditions):
- **0.3.0 predates the duplicate-event fix (9d4f26d) and the lost-race fix (f9d8d9b)**: in 0.3.0 a connection that belongs to several target groups receives an event more than once; clients have no de-duplication (`fpg-dupevents-notes.md` R1) and the effect on each screen was not separately assessed. Rebuild from main for the next hand-off (36 section 12).
- The 0.3.0 client installer and APK were never run from those exact files; no real phone, tablet, printer or second terminal has ever run the build. Expect device-level defects (Android phone landscape, Send behind the keyboard, printing).
- Error B on the client's Windows 10 laptop is unexplained; installers are unsigned (SmartScreen warning); 7-day trial licence; Wi-Fi profile must be Private; the 0.3.0 upgrade over a 0.2.x install was not run.
- Do not flip `Security.DeviceCredentialsEnforced` for the trial (older terminals would be refused; the setting is off by default).

## Verdict 3: UAT readiness: **NOT YET READY**
Meaning: the software can be handed to restaurant staff for the full-day acceptance run in 35.

Gates met: the UAT script exists (35); automated scenario coverage as above; migration trial on a copy; clean-PC install proven in a sandbox for 0.3.0 (fresh install only); wave 2 merged; Windows and Android UI verified in a harness and on an emulator; CI green.

Gates open (all must be closed first):
1. **Multi-device UAT (35) has not been run**, and no real printer, phone or LAN has ever been tried.
2. Hardware available: at least two thermal printers, a cash drawer, three Android phones, one tablet, a second Windows terminal, a Wi-Fi router. Real-device UI checks (touch, real DPI, maximize, OEM keyboards, predictive back) are still PENDING (15).
3. A release candidate rebuilt from main (includes 9d4f26d), a production-signed APK (owner keystore), and the installer re-verified on a clean machine (36).
4. Owner decisions that change behaviour under test: D1 cash over-tender rule, BD-17 (no Android cashier); CA items BD-10/11/12/14/15 may wait but must be known.
5. Performance: measured on 0.3.0 (25 section 8): the open misses are throughput 27-29 vs 43 bills/s, cold-burst request bill 888 ms, first Excel export after a restart 4.5 s; finalize p95 at 50 flat out is 741-801 ms; UI-thread and Android targets were not measured. These must be accepted or fixed.

## Verdict 4: Production readiness: **NOT READY**
Meaning: safe to run a real venue's takings on it.

Gates met: none of the production gates is fully met. Partially met: automated correctness of money paths; clean-install behaviour in a sandbox; migrations on a scratch copy; security code paths (device enforcement exists but is OFF); a one-hour soak without errors or a leak signature.

Gates open:
- Owner UAT approval of a full multi-device business day (35): not run.
- Physical thermal printing, cash drawer, and printer failure handling: never run on hardware (03 PRN-001/003/004/005/006 are code only).
- Real Android devices and real Windows 10/11 client machines: never run; touch, real 125-200 % monitors and maximize unverified.
- Network failure behaviour on a real LAN (internet down, Wi-Fi drop, server and database restart under load): never run; the two live Desktop E2E tests are skipped.
- Multi-hour soak (one hour done, p95 drift +45 %, cause not isolated), real LAN and the measured performance misses above.
- Release artefacts: Android release keystore and signed APK (owner; SEC-013 BLOCKED), Authenticode signing, installers rebuilt from main, clean real-PC install, upgrade from 0.2.x on a real machine.
- Real client data: migrations on a copy of the real database; `Cash.AttributionCutoverUtc` set to the deploy time; backup and restore drill.
- Security actions that only the owner can take: rotate the two leaked developer PostgreSQL passwords (still in reachable git history, values masked in fpg-security-notes), enable GitHub secret scanning and push protection, apply branch protection with the three required checks, then decide the device-enforcement flip when `credential-readiness` says ready. Nothing was rotated, rewritten or changed on GitHub.
- Accountant (CA) confirmations: BD-10 invoice number at finalize and void keeps the number, BD-11 calendar vs financial-year reset, BD-12 split rounding, BD-14 inter-state/IGST, BD-15 packaging charge tax; refunds after a closed GST period (allowed, posted to the refund day) need the CA's agreement.
- Owner confirmation of D1 (cash above the balance needs the tendered amount), BD-17, cash refund bigger than the drawer (warn only).
- Unverified rows that touch money or the floor under real use: 27 IMPLEMENTED BUT NOT VERIFIED rows (03), 7 partial (multi-table reservations, importer read-back, PERF-001, Android PDF "printed", UI polish incl. UIX-009), SEC-013 blocked on the keystore.
- Open product findings needing a decision (p19/fpg notes, not defects with IDs): "picked by me" list is unreachable with default roles; approval tokens and failure counters are in memory (lost on restart, not shared by two API instances); a closed GST period no longer refuses refunds; import-undo of a created dish keeps its stock count; chair wording differs between chip and picker.

## One-line summary
Development: READY. Controlled client test: READY WITH CONDITIONS (0.3.0 files). UAT: NOT YET READY. Production: NOT READY.

## What moved since the previous issue (evidence, not assumption)
Wave 2 merged (`fpg-wave2-notes.md`); Windows UI verified in a render harness (`fpg-uiwin-notes.md`), Android on an emulator (`fpg-uiandroid-notes.md`); performance and soak re-measured (25 section 8); 0.3.0 built and installed once in a sandbox (36); CI observed green on main and PR #8, after fixing six bugs that only CI found (33 "Final runs"). No gate that needs hardware, people or the owner's keys has moved.
