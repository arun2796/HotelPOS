# Final acceptance — 0.3.5 (2026-12-06)

Branch `feature/final-acceptance` (from main 6642a99 = 0.3.4). Evidence: `evidence/` (screens, perf, scenarios-0.3.5.txt).
Status keys: VERIFIED · FAILED — FIX REQUIRED · BLOCKED — EXTERNAL DEPENDENCY · OWNER APPROVAL REQUIRED.

## Defects found and fixed in this closure
| # | Defect (how found) | Fix / evidence |
|---|---|---|
| 1 | Combine into an order still in the kitchen crashed (EF "association severed") — race test | Order.AbsorbItemKeepingBatch sets OrderId; `CrossWaiterCombineTests` |
| 2 | After cross-waiter combine, Ready notice named T01/waiter1 for T02 food | KitchenSync ReadyOrigin uses the ticket's table/waiter |
| 3 | Original waiter could not confirm pickup of their moved food | PickupPolicy accepts the source order's waiter (WaiterPickup); others still Forbidden |
| 4 | Departed freed T02 chairs but left T02 Occupied | ChairLifecycle re-checks every table whose chairs it frees |
| 5 | Second table vanished from both waiters' My Tables | GetMyTables shows an order on every table where it holds chairs |
| 6 | Cashier at 1366x768 @125% (1093x614 DIP): bill lines scrolled away | Adaptive workspace (queue drawer, pinned header/totals/actions); render test at 1093x614/1024x600/1180x640 |
| 7 | Waiter builder kept the full chair picker above the menu | Compact customer-context line + "Chairs" expander; bUnit tests; live APK screenshot |
| 8 | Waiter screens showed money without ₹ | Shared Rupees formatter on waiter screens |
| 9 | Picker highlighted the next free letter instead of the order's own bill | ChairPicker marks the order's bill |
| 10 | My orders → lettered group opened the table overview (extra tap); timeline labels ran together (live APK) | orders/{id} for lettered groups; timeline width/spacing |
| 11 | E2E test reused one DB that aged past the 7-day trial | per-run DB, dropped after; test passes |
| 12 | Perf tracker quoted p99 as p95 (table map, payment) | corrected; tool now prints owner targets next to the strict 300 ms budget |

## Requirement status
| Area | Requirement | Status | Evidence |
|---|---|---|---|
| Workflow | Independent groups on one table, separate chairs/bills, occupied chair refused | VERIFIED | scenarios-0.3.5.txt A0–A4, A12–A13; ChairScenarioTests |
| Workflow | Joined 4+6 tables, 10 guests, one order/bill, add from either table, release | VERIFIED | B1–B8; MergedTableScenarioTests |
| Workflow | Same-customer additional order = new KOT with only new lines | VERIFIED | A5; live APK (+ADD B2) |
| Workflow | Accept → Preparing; Ready; pickup / kitchen Served; no double completion | VERIFIED | A6–A8; live APK accept |
| Workflow | Cross-waiter combine: ownership, tickets, pickup, serving table, chairs, My Tables, bill, payment, departure | VERIFIED (after fixes 1–5) | D1–D9; CrossWaiterCombineTests (6) |
| Workflow | Drafts survive offline + app kill; Continue order on Draft | VERIFIED | live emulator drill (0.3.3) |
| Workflow | Held orders, transfers, reservations/waitlist, refunds, cancellations | VERIFIED (automated) | Application/Api suites; not re-walked live |
| Finance | Parcel 4×40+5 = 165 before GST, once per line | VERIFIED | C1–C2 live; ParcelChargePerLineTests |
| Finance | Mixed UPI+cash exact; UPI excluded from drawer; X-report | VERIFIED | A10, C3; live-flow 13-cashier-x-report |
| Finance | Combine shows every affected bill; refuses unselected split parts; 2–6 limit | VERIFIED | PaymentFlowTests; Desktop combine tests |
| Finance | Concurrent payments / duplicate retries / lost response | VERIFIED | TwoPaymentsAtOnce stress; drills; restart drill |
| Finance | Combined bill rounding: one round-off instead of two (₹1 difference possible) | VERIFIED + DOCUMENTED | CrossWaiterCombineTests |
| Finance | GST policy items (closed-period refunds etc.) | OWNER APPROVAL REQUIRED | accountant |
| UI | Cashier vs reference (cards, payment panel, method tiles, ₹) | VERIFIED | fa-cashier-*.png; live-flow-0.3.5 |
| UI | Cashier small laptop 1093x614 DIP | VERIFIED | fa-cashier-1093x614-*.png; FaDesk render test |
| UI | Waiter compact context, menu first, ₹, sticky cart | VERIFIED (emulator) | live-0.3.5-android-*.png |
| UI | Kitchen board three columns, one primary action, phone pills | VERIFIED (emulator) | live-android-kitchen-phone-after-fix.png |
| UI | Admin/Manager dashboard (₹, one status colour map, ops strip) | VERIFIED (render + live) | px-desktop-*, live-admin-* |
| Perf | Owner p95 targets at realistic concurrency (10 clients, 3 s think, 3 min, 547 cycles) | VERIFIED — strict 300 ms PASS + OWNER TARGETS PASS, 0 errors, 567/567 events | final-load-10c.*: submit 58, table 23, payment 39, kitchen 22 ms p95; reports cold ≤ 64 ms (xlsx 64 ms) |
| Perf | Sustained 15 min (2,636 cycles ≈ 5 busy days of orders) | VERIFIED — PASS both, 0 errors, 2,656/2,656 events | final-soak-15m.*: submit 99, table 70, payment 74 ms p95. WATCH: overall p95 47 → 94 ms as data grows (still ≪ targets) |
| Perf | Client-side interaction latency on a real phone / restaurant Wi-Fi | BLOCKED — EXTERNAL DEPENDENCY | emulator + localhost only; desktop cold start to window 4.0 s, warm login 0.1 s |
| Reliability | Server restart, Wi-Fi drop, app kill, duplicate taps, SignalR reconnect (E2E) | VERIFIED | drills; ConnectionResilience E2E |
| Security | Device credential races, rate limiter, ownership rules | VERIFIED | DeviceCredentialConcurrencyTests; observed 429 |
| Security | Rotate leaked dev passwords, branch protection, required checks | OWNER APPROVAL REQUIRED | GitHub settings |
| Packaging | Server/Client installers 0.3.5 (commit 520452f5), clean install, 0.3.4→0.3.5 upgrade | VERIFIED (Windows Sandbox, idle machine) | release-0.3.5\sandbox-final2\out; SHA256SUMS.txt. A run started while the PC was compiling timed out for 0.3.4 too (environmental), re-run passed |
| Packaging | Release-signed APK | BLOCKED — EXTERNAL DEPENDENCY | owner keystore password |
| Packaging | Authenticode signing of installers | BLOCKED — EXTERNAL DEPENDENCY | code-signing certificate |
| Hardware | Physical phone/tablet, thermal printer, cash drawer, restaurant Wi-Fi | BLOCKED — EXTERNAL DEPENDENCY | owner session (checklist in report) |
