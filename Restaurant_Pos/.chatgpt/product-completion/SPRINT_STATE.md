# Sprint state — product excellence pass (2026-12-05 evening)

- Branch: `feature/product-excellence` (from main e69b5ad = 0.3.2). Version still 0.3.2 (no new release built).
- Previous sprint (0.3.2 demo polish) is merged in main via PR #11.

## Confirmed defects fixed (each reproduced first)
| Area | Defect | Fix / evidence |
|---|---|---|
| Billing | Combine pulled in UNSELECTED sibling split bills | server refuses unless every part is chosen; UI ticks all parts; confirmation lists every affected bill. `PaymentFlowTests.CombiningOnePartOfASplitBill_IsRefused_UntilEveryPartIsChosen` |
| Billing | 2–6 bill limit not enforced in UI | Combine disabled with reason. `Combine_IsDisabledWithAReason_OutsideTwoToSixBills` |
| Billing | `TwoPaymentsAtOnce` flake = real race: bill+order read unlocked, loser got INVALID_STATE_TRANSITION | bill row `FOR UPDATE` before read; stress test 8 bills x 3 concurrent payers, DB-level one payment + one invoice each. Money was never wrong |
| Billing | Blank dish names on bill lines | DTO fallback DisplayName → name + portion; fixtures realistic |
| Cashier UI | ~18 stacked queue controls, competing actions | compact queue (segmented status, dropdowns, More menu), one primary action; 1024x768 queue full height |
| Desktop | Status colours differed between donut/legend/chips | one state→colour map (`StatusPaint`) |
| Desktop | Truncated waiter/status/elapsed; "246 h 05" | grid widths + tooltip; "10 d 6 h" |
| Desktop | Money without ₹; KPI cards 3+2 oversized at 1366 (live app) | `Rupees.Format` ₹ Indian grouping; one row of 5 compact cards |
| Desktop | Manager had no operations view | "Operations now" strip from existing data |
| Desktop | Tables toolbar 3 rows, legend cut by footer (live app) | 1–2 rows, legend popup |
| Android | Broken-image glyph for missing pictures | initials placeholder + onerror |
| Android | Large menu cards on phones | 72 px rows, steppers on card, sticky cart above bottom nav |
| Android | Device credential races (32 Keystore reads, id/secret torn read, 401 storm) | single-flight store + session generation; 4 tests failed before |
| Android | Kitchen phone: KPI cards took 57% of screen (real APK on emulator) | pill row; tickets start much higher (live screenshot) |
| Android | First screen waited for SignalR (~7 s after sign-in) | data loads in parallel with hub |
| API perf | Server bound IPv4 only: localhost clients waited ~2 s per new connection (2.3 s login, 4 s "Connecting") | Kestrel `[::]` dual-mode; `[::1]` 2.04 s fail → 14 ms |
| API perf | First Excel export 5,874 ms | document warm-up at start → 273 ms (pdf 655 → 129 ms) |

## Verified, no change
- Parcel 4×40+5 = 165 (tests). Repeat order → new KOT batch with only new lines, seen live on the device (KOT 1004-2, +ADD, B2).
- Kitchen Accept on the real APK: immediate busy state, ticket moves to Preparing, no fake success.
- Kitchen Served / waiter pickup / counter handover: no duplicate completion (tests from 0.3.2).
- Scenario coverage (PostgreSQL integration): one table/three groups, chair conflicts, partial departure, paid-but-seated, ten guests T01+T02, consolidation, refunds in later shift/after day-end, full business day over HTTP.

## Round 2 (owner "yes" to the 9.5 plan) — 0.3.3
- Android badges: shared `StatusTone.Billing` (purple) on desktop + Android; Paid green on both; lime floor tile removed.
- Live owner scenarios over HTTP as real roles on a FRESH demo DB (scenarios2.ps1): 27/28 checks PASS — A (T03: Bills A/B/C on chairs 1-2/3/4, chair conflict 409, Continue Order = new KOT with only 2 extra, Accept→Preparing, kitchen Served + waiter pickup, late Served changes nothing, UPI+cash settle, PaidSeated until Departed, Departed frees only 1-2), B (T04 4 + T12 6 joined, 10 guests, one order, other table opens same order, items for T12 same order, one bill, paid, all 10 chairs released), drills (same idempotency key → same order / one payment), X-report drawer = cash only (UPI 273 excluded). The 1 FAIL was a harness status-code check (201); the line itself was correct.
- Parcel rule LIVE: item ₹40 + ₹5 packing, qty 4 → line 165.00, bill food 160 + parcel 5 = subtotal 165, GST 8.25, total 173.
- Server restart drill: order sent, API killed and restarted (4 s), same request replayed → same order #1012, token still valid.
- Wi-Fi drop + app kill drill (emulator, real APK): offline banner, Send disabled (no fake success); app killed offline, network back, reopened → "Unsent items from earlier were restored" → sent → server has exactly 1 item / 1 KOT.
- Live defects found and fixed: (1) Draft order had no "Continue order" (stranded local items) → fixed + test; (2) takeaway queue card text wrapped 1 letter per line → NoWrap; (3) "Combine 1 bills" → "Combine 1 bill".
- Live desktop note: this laptop runs 125% scaling; a 1366x768 window = 1093x614 DIP → stacked cashier layout hides bill lines; maximised (1536x864 DIP) the 3-column cashier is correct (live-cashier-maximized-1920x1080-125pct.png).
- Windows Sandbox (clean Win 11): fresh 0.3.3 install Healthy; 0.3.2 install then upgrade to 0.3.3 Healthy, apiVersion 0.3.3, cluster kept.
- Release 0.3.3 files: C:\a-personal\release-0.3.3 (Server, Client installers, android\HotelPOS-Staff-0.3.3-debugsigned.apk, sandbox\out logs + screenshots).

## Test evidence (0.3.3 candidate, final run)
Domain 821/821 · Application 644/644 · Api 341/341 · Client 542/542 · Desktop 790/792 (2 skipped). Android Release build 0 errors (SDK 10.0.300).

## Performance evidence (evidence/perf/px-realistic.*; 5 clients, 3 s think time, dev laptop with builds running)
CORRECTED 2026-12-05 (earlier text quoted some p99 values as p95; raw JSON and summary always agreed): table map p95 157 / p99 373 ms · submit order p95 360 / p99 716 ms · payment p95 243 / p99 400 ms · request bill p95 192 / p99 244 ms · kitchen start p95 175 · kitchen ticket event to client p95 357 ms · common reports cold <= 92 ms · xlsx first 5.9 s -> 0.27 s after fix. Tool verdict FAIL = strict uniform 300 ms budget (submit order 360); owner per-operation targets all met (see the owner-targets section the tool now prints). Live single calls: order 158 ms, append 100 ms. Real-phone timings not measured (emulator only).

## Screenshots (evidence/screens)
- Live desktop (real app, scratch DB): live-admin-{dashboard,tables,billing,kitchen}-1366.png (before fixes)
- Live Android (real APK, emulator 1080x2400): live-android-kitchen-phone-1080x2400.png (before), live-android-kitchen-phone-after-fix.png, live-android-kitchen-after-accept.png, live-android-signin-keyboard.png
- Harness renders after fixes: px-cashier-*, px-desktop-*, px-android-*

## Open / blocked
- OWNER DECISION: default Cashier cannot combine dine-in bills of different waiters (merge needs orders.edit.any). Allow for Cashier?
- Cashier screens show amounts without ₹ (shared Billing.Money formatter; dashboard uses ₹). Tables toolbar 2 rows at 1366 with sidebar open.
- Phone order builder keeps the chair picker above the menu after chairs are locked (pushes dishes below the fold) — UX polish candidate.
- Release-signed APK needs the owner keystore password (debug-signed only).
- No physical phone/tablet, printer, cash drawer or real Wi-Fi LAN in this pass (emulator + localhost only).
- Reference 4-panel image not available in this environment.

## Next action
Owner: PR for feature/product-excellence (CI), cashier-combine decision, keystore, 1-hour real-hardware session.
