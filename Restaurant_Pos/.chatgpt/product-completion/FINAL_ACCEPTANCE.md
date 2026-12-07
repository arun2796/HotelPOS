# Busy-service pass — 2026-12-07 (branch `feature/busy-service-usability`, from main 91412740)

Isolated demo server (fresh DB `hotelpos_busyday_1207`, :5100) with 28 tables (2/4/5/6/8 seats), 206 dishes, 3–4 stations, 6 waiters,
2 tills. Full-day API simulation `tools/scenarios/busy-day.ps1` (fresh DBs, 223 items): **82 PASS / 0 FAIL**, 67 bills
(`evidence/busy-day-2026-12-07.txt`). Live: release-build code on the Android emulator (WebView driven over CDP, timed per tap) and the
WPF app through UI Automation (`--profile busyday`).

## Defects found and fixed
| # | Defect (how found) | Fix / evidence |
|---|---|---|
| 13 | Counter combine of two bills whose food was already **Served** failed ("Order N is Served and cannot be cancelled") — simulation | `Order.CloseAsConsolidatedSource` (kitchen band, no lines left); `Combine_WhenBothFamiliesHaveAlreadyBeenServed_…` |
| 14 | Day End closed while **paid guests never marked Departed** still held chairs (18 chairs in the run) → seated next morning — simulation | Overridable `SEATED_GUESTS` check; desktop opens Tables; `Precheck_ListsPaidGuestsStillSeated_…` |
| 15 | Cashier toast "**Paid. Table T01 is free.**" while the server kept chairs PaidSeated (BD-01); takeaway got "Table  is free." — live desktop | Message names the guests and Departed; `SettlingABill_NeverSaysTheTableIsFree_…` |
| 16 | Waiter Home drew the **whole floor twice** (card grid ≈2½ screens at 28 tables) above My tables / Ready to pick up; pulled the full table map every refresh — live APK | Ready + Bill requested first, then My tables; compact free-table list; one all-clear line; no table-map call; `Home_PutsReadyFoodAndBillsFirst_…` |
| 17 | "**Two more Dosas**" meant searching 206 dishes again; every plain dish went through the options sheet — live APK | "On this order" chip (default in Continue order); first tap on a plain dish adds it (a second tap still opens the sheet for a differently-instructed line); `AppendMode_OpensOnThisOrdersDishes_…` |
| 18 | Bill queue rows / payment methods / KPI tiles announced to screen readers as class or record dumps — UI Automation | Readable `ToString()`; `ListRows_HaveReadableAutomationNames` |

## Task measurements (emulator, release code, think time excluded)
| Task | Before (0.3.5) | After | |
|---|---|---|---|
| T05 asks for 2 more Masala Dosa → add-on KOT accepted | 7 taps + 11 typed chars, 1.30 s app time | **5 taps, 0 typed**, 0.52 s warm | add-on POST 448 → 148 ms |
| Waiter Home → see Ready food + Confirm pickup | below 22–28 table cards (scroll ≈2½ screens) | first section under Quick actions, no scroll | |

Desktop (UI Automation polling included, so conservative): login → shell 751 ms; warm module switch Cashier home ≤129, Closed Bills ≤120,
Takeaway ≤183, Billing ≤217, Tables ≤256 ms; cash payment ₹882 with ₹1,000 tendered → change ₹118, invoice issued, queue 7 → 6.
Start-up: window shown 410 ms, start-up flow 579 ms (PERF trace).

## Simulation latency (localhost, p50 / p95 ms; owner target)
Table refresh 189/242 (500) · submit 59/107 (750) · 6 simultaneous submits 104/257 (750) · add-on 51/76 (750) · payment 48/76 (1000) ·
reports 50/96 (2000) · kitchen actions 35/≈50 (500).

## Reconciliation (simulation, final run)
67 bills, 0 arithmetic problems (lines, parcel, discount, GST, round-off, paid = total). Payments report = both X-reports = Day End:
Cash ₹27,088 (₹50 refunded), Card ₹14,279, UPI ₹14,454. Till 1 expected = float 2,000 + cash 12,122 − refund 50 = ₹14,072, counted
14,072 (0 variance); till 2 = 1,500 + 14,966 = ₹16,466 (0 variance) — UPI/card never in the drawer. Day End gross ₹55,821, discounts 112,
tax 3,396.75, refunds 50, net ₹55,771. Parcel 4 × 40 + 5 = ₹165, once per line. Concurrency: last-3-Vada race, two cashiers on one bill,
lost payment response retry, double-tap Send — one winner / one payment / one order each.

## Regression (one full run after the changes)
Domain 821 · Application 653 · Api 341 · Client 561 · Desktop 833 (+2 skipped) = **3,209 passed, 0 failed** (each test project run
separately; `dotnet test HotelPOS.sln` stops at NETSDK1147 because the Android project needs SDK 10.0.300).

## Still open (not engineering)
Release build of these changes (version bump, installers, APK) not made in this pass · release-signed APK needs the owner's keystore ·
Authenticode certificate · physical phone/tablet, thermal printer, cash drawer, restaurant Wi-Fi · GST policy items (accountant) ·
rotate leaked dev DB passwords / branch protection (owner).

---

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
