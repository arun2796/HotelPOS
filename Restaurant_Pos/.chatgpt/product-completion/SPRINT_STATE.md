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

## Test evidence (integrated branch, final run)
Domain 821/821 · Application 644/644 · Api 341/341 · Client 528/528 · Desktop 765/767 (2 skipped). Android Release build 0 errors (SDK 10.0.300).

## Performance evidence (evidence/perf/px-realistic.*; 5 clients, 3 s think time, dev laptop with builds running)
table map p95 373 ms · submit order p95 360 ms · payment p95 400 ms · request bill p95 244 ms · kitchen event to client p95 357 ms · common reports cold ≤ 92 ms · xlsx first 5.9 s → 0.27 s after fix. Live single calls: order 158 ms, append 100 ms. Real-phone timings not measured (emulator only).

## Screenshots (evidence/screens)
- Live desktop (real app, scratch DB): live-admin-{dashboard,tables,billing,kitchen}-1366.png (before fixes)
- Live Android (real APK, emulator 1080x2400): live-android-kitchen-phone-1080x2400.png (before), live-android-kitchen-phone-after-fix.png, live-android-kitchen-after-accept.png, live-android-signin-keyboard.png
- Harness renders after fixes: px-cashier-*, px-desktop-*, px-android-*

## Open / blocked
- OWNER DECISION: default Cashier cannot combine dine-in bills of different waiters (merge needs orders.edit.any). Allow for Cashier?
- Android chips still show Bill requested amber / Paid tone from the shared StatusTone; desktop now purple/green (needs a shared StatusTone.Billing — contract change).
- Desktop live re-check of the redesigned screens not repeated after merge (renders only). Tables toolbar 2 rows at 1366 with sidebar open.
- No installer/APK rebuilt from this branch; no clean-VM install; release-signed APK needs keystore password.
- No physical phone/tablet, printer, cash drawer, LAN Wi-Fi drop or server-restart drill in this pass.
- Reference 4-panel image not available in this environment.
- Branch not pushed (needs owner approval).

## Next action
Owner: approve push + PR, wait for CI, decide cashier-combine permission. Then: 0.3.3 build + sandbox install + phone check.
