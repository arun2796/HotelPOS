# Real-device UAT defect closure — 2026-12-08 (branch `fix/uat-defect-closure`, from `feature/busy-service-usability` → main 91412740)

Owner trial on Windows Desktop and Android found five operational defects that the automated suites missed. UAT-01, UAT-03 (Android)
and UAT-04 were reproduced as failing tests on the old code, built from the payloads the server really sends (the old Desktop test had
put a current order on a paid group, which the server never does). UAT-02 and UAT-05 were reproduced by reading the code paths (pencil →
`EditNote`; View → `RequestBillAsync` / `Tables` with a null id); their tests drive commands that did not exist before. All fixed at the root. **Status per defect: FIXED and VERIFIED LIVE on this PC (WPF app through UI
Automation, Android emulator through CDP) against an isolated database — physical phone/tablet re-walk by the owner still PENDING.**
None is marked closed on a unit test alone; the live walk is below.

| ID | Root cause | Source files changed | Before → after | Windows evidence | Android evidence |
|---|---|---|---|---|---|
| UAT-01 (P0) Desktop could not start a second customer group on a partly occupied table | `TableDetailsViewModel.ShowNewOrder` required `CurrentOrderId == null`; the server already accepts a new group that names free chairs (CreateOrder + ChairLifecycle lock/validate) | `Desktop/Modules/Tables/TableDetailsViewModel.cs`, `TableDetailsView.xaml`, `Desktop/Modules/Orders/OrderBuilderViewModel.cs` | Only the existing order offered → **Continue order** + **New order · N free chairs** (never on joined tables, whose party owns every chair; refused for viewers). Guests keyed and capped at the free chairs; the builder preselects free chairs and the guest count follows tapped chairs (Android parity). Always a new order (no order id) | `PartialTableAndPaidSeatedTests` UAT01 ×3 (6 of 7 new tests failed on the old code) | Android already used ChairPicker → new order; unchanged |
| UAT-02 (P1) Pencil on a cart line only edited the note | Desktop pencil bound to `EditNote`; Android edit removed and re-added the line when extras changed (moved it, merged it into an identical line) | `CartItemViewModel.cs`, `ModifierPickerViewModel.cs`, `OrderBuilderViewModel.cs`, `OrderBuilderView.xaml`, `Client.Shared/Services/OrderComposer.cs`, `OrderBuilderPage.razor` | **Edit item** reopens the picker with portion, extras, quantity, note and parcel preselected; line-total preview; **Update item** writes into the same line (same object, same place, no merge); Cancel keeps it. Required choices, counted stock and sold-out checked. Separate cooking-note key. Sent lines still go through the amendment actions | `EditCartItemTests` ×7 (Half Biryani ₹280 + Raita ₹20 = ₹300; Full ×2 = ₹1,040; parcel ₹10 once) | `OrderComposer.Customize` + `CustomizeCartLineTests` ×3 |
| UAT-03 (P1) Adding food to a sent delivery asked for the customer again (Android) | `ApplyOrderMetadata` restored the channel but not the customer; `ApplyDraft` then blanked it from an append draft; `SendAsync` validated delivery details for every send | `OrderBuilderPage.razor`, `WaiterApi.cs`, new `UpdateDeliveryDetails` command + `PUT api/orders/{id}/delivery-details`, `OrderContracts.cs`, `AuditActions.cs`; Desktop `OrderBuilderViewModel.cs`/`.xaml` | Customer comes from the order; required only to **create** a delivery (new or held); appends/supplementals never ask. Compact customer line + **Edit details** (waiter or manager, until billed, audited) | Desktop shows the same customer line in append mode; `UAT05_ContinuingASentDelivery…` | bUnit `DeliveryContinuationScreensTests` ×3 (the add-food test failed on the old page); Application `Create_DeliveryOrder…` (append keeps customer; edit/validation/ownership) |
| UAT-04 (P0) Table showed Available with chairs 1, 2, 4 PaidSeated; paid group could not be released | (a) A paid group is neither an active bill letter nor the table's current order, so Desktop never loaded it and **Mark departed** never appeared; a chair tap set the group but `TargetOrderId` ignored it unless the table had several active groups. (b) **Release table** (both clients) was offered on Occupied-with-no-current-order, which is exactly the PaidSeated state; `ReleaseTable` set the table Available and left the chairs PaidSeated with active links | `ReleaseTable.cs`, `TableDetailsViewModel.cs`, `TableDetailsView.xaml`, `TableDetailsPage.razor` | Paid groups listed from their chairs ("Bill A · chairs 1,2,4 · #1012 · paid, still seated"); the only group opens by default; chair tap opens any group; Mark departed follows the server capability (cashier included where granted). Server refuses Release while any group holds chairs and names the group; clients hide it and Occupy. Departure frees only that group's chairs (or Cleaning) | `PartialTableAndPaidSeatedTests` UAT04 ×4 (incl. the owner's Available+PaidSeated state) | Release hidden while chairs are held; server `ReleasingATable_WhileAPaidGroupStillSits…` (failed on the old handler) |
| UAT-05 (P0) Desktop could not reopen/continue a sent takeaway or delivery | Dashboard View → `Tables` with a null `TableId`; Orders and My Orders View called `TablelessOrders.OpenAsync`, which **requested the bill** (looking at an order sent it to billing) and offered no Add items | new `OrderNavigation.cs` (+`OrderFocus`), `ActiveOrdersViewModel.cs`/`.xaml`, `OrderListViewModels.cs`, `OrderListView.xaml`, `DashboardViewModel.cs`, `OrderBuilderViewModel.cs`, `StatusLabels.cs`; Android builder title | One channel-aware path by OrderId: **View** (dine-in → its table; takeaway/delivery → Orders detail pane with customer and KOT history, or the builder for staff without the Orders screen), **Continue order** (same order, new KOT; supplemental once paid; held → resume), **Bill** only on its own button. Back/Send return to the same order. Titles "Delivery · Adding to order #N"; My Orders totals in ₹ | `OrderContinuationTests` ×8, `ContinueDeliveryBuilderTests` | Title "Delivery · Order #N · Add items" |

## Cross-platform parity checked (code review, both clients against the same server rules)
New group on free chairs (server CreateOrder with chairs; both clients now offer it) · item edit in place (shared `OrderComposer` rule
mirrors `CartItemViewModel`) · delivery details required only on create · Release refused while chairs are held (server, both clients) ·
Mark departed from the server capability (Desktop now uses it like Android) · supplemental after payment (unchanged builder path on both).
Not changed: joined-table party rules (MT2), cross-waiter combine, transfers.

## Live re-walk (2026-12-08, isolated DB `hotelpos_uat_1208`, API 0.3.6 on :5102)
"Before" = the pre-fix builds of 2026-12-07 (WPF app, Android 0.1.0 debug build); "after" = 0.3.6 from this branch, same server and data.
Setup (orders, the T02 payment, kitchen steps of #1005) went through the API as the named staff — the same calls the screens make; every
defect action was done in the real UI. Screens: `evidence/uat-2026-12-08/` (`before-*`, `after-*`); server read-back: `verify-desktop.txt`.

| # | Scenario | Before (screen) | After (screen → server record) |
|---|---|---|---|
| 1 | T01 Bill A C1/C2 → Bill B on C3 → another on C4 (Windows) | Only Add items / Merge / Combine / Cancel (`before-T01-details`) | **New order · 2 free chairs** + **Continue order**; builder greys C1/C2, preselects C3 → #1006 Bill B C3; then **New order · 1 free chair** → #1007 Bill C C4; button gone at 4/4 (`after-T01-*`) |
| 2 | Edit unsent Half Biryani, add Raita, change portion and quantity (Windows) | Pencil only (`before-builder-pencil`) | **Edit item** → Half ₹280 + Raita = **Line total ₹300.00**; Full ×2 → ₹1,040; Update item → one line "Mutton Biryani (Full) · Raita" → server #1006: 2× Full + Raita = 1,040.00 (`after-edit-item-*`) |
| 3 | Android: delivery sent, reopen, add food | Sheet "Customer name, phone, and delivery address are required." with empty fields (`before-android-delivery-after-send`) | "Delivery · Order #1005 · Add items", customer line + Edit details, no sheet → KOT 1005-2 on #1005 (`after-android-*`) |
| 4 | Paid group still seated on T02, mark departed (Windows) | No Mark departed; chair tap opens nothing; Release offered — the 0.3.6 server now refuses it: "Bill A (#1002) on chairs 1,2,4 has paid and is still seated. Mark the group departed…" (`before-T02-*`) | "Bill A · chairs 1,2,4 · #1002 · paid, still seated" + **Mark departed** (no Release) → T02 Available, C1–C4 Free, #1002 Completed, audit `Order.GroupDeparted` (`after-T02-*`) |
| 5 | Takeaway sent, reopen, add items (Windows) | Orders **View** requested the bill (#1003 → BillRequested, bill created) and jumped to Billing (`before-orders-view-takeaway`) | View shows the order only; Continue order → server's "withdraw the bill request first" → withdraw with reason → KOT 1003-2 on #1003, audit `Order.BillWithdrawn` |
| 6 | Delivery sent, reopen, add items (Windows) | — | "Delivery · Adding to order #1004" + customer → KOT 1004-2, customer kept |
| 7 | Dashboard View per channel | Takeaway View → plain Tables, no order (`before-dashboard-view-takeaway`) | Delivery View → Orders screen on #1004 with customer, KOT history, Continue order, Bill now (`after-dashboard-view-delivery`) |
| 8 | Android → Windows → kitchen → counter | — | #1005 continued on Android (1005-2) and Windows (1005-3); kitchen served all three; Windows counter: no-shift guard asked to open a shift, then cash ₹305.00, invoice INV-202612-000002, order Completed |
| 9 | Joined 4+6 tables, ten guests | — | `busy-day-0.3.6.txt` L1/L2: joined, one order, 10 chairs |
| 10 | Duplicate send, payment protection, stock, parcel once per line | — | `busy-day-0.3.6.txt`: double tap → one order/KOT; two cashiers → one payment; lost-response retry → one payment; last-3-Vada race one winner, sold-out refused, refill; parcel once per line; 67 bills reconcile — **77 PASS / 0 FAIL** |

Found during the walk and fixed: menu categories and chairs were announced to screen readers as code ("MenuCategoryDto { … }", a class name);
the picker price had no ₹; Back read "Tables" while continuing a delivery; Android offered a Dine-in/Parcel toggle when adding to a delivery.

## Regression
Domain 821 · Application 654 · Api 341 · Client 567 · Desktop 856 (+2 skipped) = **3,239 passed, 0 failed** (each project separately;
Desktop and Client re-run after the walk fixes). Two tests caught real gaps on the way: the authorization matrix (new route) and an
older-server order with no channel (now treated as dine-in when it has a table).

## GitHub Actions
The red run on 91412740 is **Dependabot** ("nuget in /Restaurant_Pos - Update", step *Run Dependabot*), not the application: CI on the same
commit passed, and the two github-actions Dependabot updates on 2bc35d69 passed. The public annotation only says "The updater encountered
one or more errors"; the log needs repository write access (network/updates/1767237468). Probable cause, **not confirmed**: the NuGet
updater restores every project under /Restaurant_Pos including `HotelPOS.Android` (`net10.0-android`), which needs the maui-android
workload (the same NETSDK1147 seen locally). Owner action: open that update log; if confirmed, exclude `src/HotelPOS.Android` from the
nuget update (Dependabot `exclude-paths`) — no application change needed.

## Still open
Owner re-walk on physical phones/tablets and the venue PCs · install test of the 0.3.6 installers on a clean machine · Dependabot log
(owner access) · items from the earlier passes (Authenticode, thermal printer, cash drawer, GST policy).

## Release 0.3.6 (`C:\a-personal\release-0.3.6`, built from 8bde6011)
| File | SHA-256 |
|---|---|
| HotelPOS-Server-Setup-0.3.6.exe (API, PostgreSQL 18.6, client update + signed latest.json) | 7799a679ee803919cd67e9d1a17437a0ac253c7633553e3c4055e7410b8dfa3a |
| HotelPOS-Client-Setup-0.3.6.exe | 2f784dd45cbe58480d838f9ec274ed769e7327b4469575dcfd3fe81b3fafaa12 |
| android/HotelPOS-Staff-0.3.6-release.apk (com.hotelpos.staff 0.3.6 / 306) | 8283d5d5095d8b27e13594fa7b336786475c1bff37ab1d3b5ae71498d2167d75 |

Source check: published assemblies report 0.3.6 and contain strings that exist only in the fixed code ("paid, still seated", "free
chair", "has paid and is still seated", the delivery-details route). APK signed with the same release certificate as 0.3.5
(SHA-256 899bebf7…a4fd13), so phones update in place. The live walk ran on c47da4f6; the five small walk fixes in 8bde6011 are covered by
the re-run Desktop/Client suites, not re-walked. The installers have not been run on a clean machine in this pass.

---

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
