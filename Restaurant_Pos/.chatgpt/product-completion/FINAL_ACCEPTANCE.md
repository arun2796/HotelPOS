# Client UAT — Android table operations parity (Merge / Add guests from Quick Action and My orders) — 2026-12-16 (branch `fix/uat-2026-12-16-table-ops-parity`, from main 898faa8e, version 0.3.11)

The client reported (video, not on this PC; reproduced live from the written scenario on the 0.3.10 build first) that **Merge table** was
missing when a dine-in order was created through Quick Action or opened from My orders, but present when the same order was opened from
Tables. Checkpoint tag `checkpoint/pre-uat-2026-12-16` = 898faa8e.
**Status: FIXED and VERIFIED LIVE on this PC (Android emulator `hotelpos_e2e`, isolated DB `hotelpos_uat_1216`, API :5108); owner re-walk on
the physical phones PENDING.**

| ID | Defect | Root cause | Fix | Regression protection |
|---|---|---|---|---|
| TO-01 (P1) | Merge table (and Change seats, Add guests, party summary) missing for an order opened by `orders/{id}` — Quick Action, My orders, Home | `TableDetailsPage` gated ShowMerge / ShowUnmerge / ShowAddGuests / ShowChangeSeats / ShowOpenPrimary / PartySummary on `OrderId is null` (the route), and Merge / Unmerge / Occupy / Release sent the route `Id`, which is **0** on `orders/{id}`. My orders opens every order with a bill letter by `orders/{id}`, and every Quick Action lock carries Bill A | Capabilities come from the loaded table + order + permissions + server capabilities (`OrderTakesTableOps`); operations use `ShownTableId` (the order's own table) and merges `PrimaryTableId` (companion → primary). The builder's customer line gets **Merge table** / **Add guests**, opening that exact order (`orders/{id}?do=merge|add-guests`, same rules). The primary (or its order) can **Unmerge T11**. Table-entry actions (New order, Occupy, Release table, Seat waitlist) stay with the table entry | `Client.Tests/WaiterScreensTests.TableOpsParity.cs` (12 tests; 8 fail on 0.3.10) |
| TO-02 (P2) | A joined party's My orders / Home card read "Table T03 - Bill A - Chairs 1,2,3,4,5,6" | `OrderSummaryDto` label built from bare chair numbers (the detail already used per-table chair refs) | Summary carries `ChairRefs` (additive) and uses them when the party spans tables | `Application.Tests/Floor/AddGuestsToBillTests.HeldDraft_MergeBeforeFood_…` (fails on 0.3.10 with "Chairs 1,2,3,4,5,6") |

## Live walk (2026-12-16, isolated DB `hotelpos_uat_1216`)
Android on the `hotelpos_e2e` emulator, 0.3.10 debug build for "before", 0.3.11 debug build for "after", driven over raw CDP as waiter1;
kitchen and cashier steps through the API (kitchen1, cashier1). Read-backs are the server's. Evidence: `evidence/uat-2026-12-16/`.

| # | Scenario | Result | Evidence |
|---|---|---|---|
| 1 | **Before (0.3.10)** Quick Action → T02 → lock C1-C4 | Held #1002 Bill A; builder has no table operations | before-android-01 |
| 2 | **Before** same order from My orders (`orders/2`) vs Tables (`tables/2`) | My orders: Continue, Release a chair, Cancel — **no Merge, no Change seats, no summary**. Tables: + Change seats, **Merge table**, summary | before-android-02/03 |
| 3 | **After (0.3.11)** #1002 from My orders and Tables | Identical: Continue · Release a chair · Change seats · Merge table · Cancel; same summary "T02 · Bill A · #1002 · 4 guests · 4 of 4 chairs allocated" | after-android-02/03 |
| 4 | Quick Action → T03 → lock C1-C4 (held #1003, no food) | Builder customer line: "T03 · Bill A · Chairs 1, 2, 3, 4 · 4 guests · #1003" + **Merge table** + **Add guests** | after-android-01 |
| 5 | Builder → Merge table → T11 (6 chairs) | Opens `orders/3?do=merge`, the merge sheet lists only free tables; server: `POST api/tables/3/merge` (the order's table), T11 MergedInto T03; "T03 + T11 · Bill A · #1003 · 4 guests · 4 of 10 chairs" | after-android-04 |
| 6 | Add guests to Bill A → six T11 chairs | "4 guests + 6 = 10 guests on one bill"; server: one order #1003, Bill A, Draft, 10 guests, 10 distinct chairs T03-C1..C4, T11-C1..C6; no new order | after-android-05/06 |
| 7 | Continue order; KOTs | KOT 1003-1 whole party (Gulab Jamun); 1003-2 Masala Chai serving [T03-C1, T11-C1]; 1003-3 Butter Naan serving [T11-C4] | after-android-07/08 |
| 8 | #1003 from My orders, Tables T03, companion T11 | Same actions (Continue, Release a chair, Change seats, Merge table, **Unmerge T11**, Cancel) and summary from both; T11 offers Go to T03 + Unmerge; card "Tables T03 + T11 - Bill A - Chairs T03: 1-4; T11: 1-6" | after-android-09/10 |
| 9 | Kitchen ready → Mark served → Request bill | Merge / Add guests gone at the bill; Withdraw bill request offered | after-android-11 |
| 10 | Cashier (shift, claim, cash) | One bill "Tables T03 + T11 - Bill A - Chairs T03: 1-4; T11: 1-6", 3 lines, ₹168.00 incl. GST, Settled, INV-202612-000001; 10 chairs PaidSeated | API read-back |
| 11 | Mark departed | Order Completed; T03 and T11 Available, all chairs Free, T11 unjoined | after-android-12 |
| 12 | Independent groups | #1001 (T01) and #1002 (T02) unchanged throughout (4 guests, 4 chairs, Draft) | API read-back |
| 13 | Conflicts (API, live) | Merge of occupied T02 refused; two simultaneous merges of T12 → one winner; adding a chair held by another bill refused, order unchanged | API read-back |

## Regression (2026-12-16, after both fixes)
Domain 821 · Application 679 · Api 341 · Client 607 · Desktop 886 (+2 skipped) — **all passed**, run project by project.
Checklist rows K11 / K12 added to `docs/ops/14-client-uat-regression-checklist.md`.

## Release 0.3.11 (`C:\a-personal\release-0.3.11`, checksums in `evidence/uat-2026-12-16/SHA256SUMS-release-0.3.11.txt`)
`HotelPOS-Server-Setup-0.3.11.exe`, `HotelPOS-Client-Setup-0.3.11.exe`, `android/HotelPOS-Staff-0.3.11.apk` (release-signed, same
certificate as 0.3.10, SHA-256 899bebf7…fd13, so it updates 0.3.10 in place), `Reset-HotelPOS-Machine.ps1`. No database migration.

## Not changed / open
- Desktop table screen: not part of the report (it opens orders by table); unchanged.
- Release a chair / Change seats stay offered at Bill requested because the server's capability list allows them (same as before on the Tables route).
- Owner re-walk on physical phones; the release APK was signed but installed only as the debug build on the emulator.

---

# Client UAT — Quick Action chair locking and desktop menu workspace — 2026-12-11 (branch `fix/uat-2026-12-11-quick-action-chairs`, from main d7285da5, version 0.3.10)

The client confirmed the 2026-12-10 issues resolved and reported two more (two recordings, 2026-12-11; not on this PC, so both were
reproduced live from the written scenario on the 0.3.9 builds first). Checkpoint tag `checkpoint/pre-uat-2026-12-11` = d7285da5. The
0.3.9 serving-chair, joined-table, invoice and Add guests code was not changed.
**Status: FIXED and VERIFIED LIVE on this PC (Windows app + Android emulator, isolated DB `hotelpos_uat_1211`, API :5107); owner re-walk on
the physical phones and venue PCs PENDING.**

| ID | Defect | Root cause | Fix | Regression protection |
|---|---|---|---|---|
| QA-01 (P0) | Android: Home → Quick Action → New order → Dine-in → table → chairs → food → Send; chairs were taken only at Send | Quick Action opens the order builder on `tables/{id}/order`. Its chair picker only recorded the chairs on the phone: **Done** folded the picker and showed "T01 · Chairs 1, 2" as if settled, and the chairs reached the server with the first `POST api/orders` (Submit = true). The Tables entry instead called `CreateTableOrderAsync` (Submit = false) and opened the held order. Live 0.3.9: chairs C1-C4 stayed **Free** on the server while the phone showed them, and waiter2 could take C1. | One workflow (`ChairLocking`): the builder's picker shows **Lock chairs N - Bill X - Table T** (no phone-only Done), sends the same held-order request as the table screen, and becomes that order's builder in place (route updated). Dishes and Send wait for the lock; serving chairs are offered on the held order before any KOT; the first KOT is sent with ReplaceItems + Submit. A lost answer keeps the selection and re-sends with the **same idempotency key**; a refusal reloads the chairs. Quick Action routes a table with free chairs through the picker (existing Bill A opens that party; a free letter starts Bill B) and lists other parties' tables with free chairs. A dish kept on the phone by an older version is carried onto the held order. | `Client.Tests/WaiterScreensTests.QuickActionLock.cs` (6), `Application.Tests/Floor/QuickActionChairLockTests.cs` (2); 2 client tests rewritten to the new rule (below) |
| QA-02 (P1) | Desktop: multiple guests / joined tables, the seating and serving chips made the food menu nearly unusable | Two Auto-height wrap panels above the menu: the seating chips (row spanning all columns) and the "Dish for" seat chips (above the cards). At 1024x768 with T11+T12 (12 chairs, 8 seats) no dish card was visible at all (0.3.9 live picture). | Layout only: one compact summary ("Tables T11 + T12 \| Bill A \| 8 guests \| Chairs …" / "Serve to: T11 Seat 1, T12 Seat 2") and **Change chairs** opening a panel capped at 220 / 150 / 104 px with its own scroll; seating and serving stay separate sections. Menu cards, picture area and side columns shrink on small or scaled windows (text sizes and touch targets unchanged). Live-walk follow-ups fixed: the toggle now works through its UI Automation / keyboard Toggle pattern; a held order's summary names its bill. | `Desktop.Tests/Rendering/ScreenRenderingTests.MenuWorkspace.cs` (5 sizes x 2/4/8/10/16 guests, single + joined, folded + open, held + continued order, resize and theme keep cart / quantities / seats); the existing seat-chip render test opens the panel first |
| Build | Restore failed (NU1903) | GHSA-fq9x-gv3c-8fxr: `Microsoft.Extensions.Identity.Core` 10.0.13. The patched 10.0.16 pulls the 10.0.16 servicing line, so lifting it alone fails with NU1605. | Every Microsoft 10.0.13 pin moved to 10.0.16 together (`Directory.Packages.props`). | Restore with audit on |

Tests rewritten to the client's new rule (checklist rule 3): `Context_ANewPartysChairs_FoldIntoTheLineOnDone…` (removed: there is no phone-only
Done), `Context_ChairsFromTheTableScreen_AreSettled…` → `…ArePreselected_ButNotShownAsLockedBeforeTheServerSaysSo`,
`TwoPartiesAtOneTable…` (a dish now waits for the lock, so Bill B has no phone cart; Bill A's draft still untouched).

## Live walk (2026-12-11, isolated DB `hotelpos_uat_1211`)
Android on the `hotelpos_e2e` emulator (0.3.9 debug build for "before", 0.3.10 debug build for "after"), Windows app 0.3.9 / 0.3.10 Release
builds, kitchen through the API as kitchen1, cashier steps in the Windows app. Read-backs are the server's. Evidence: `evidence/uat-2026-12-11/`.

| # | Scenario | Result | Evidence |
|---|---|---|---|
| 1 | **Before (0.3.9)** Quick Action → T01 → C1, C2 → Done | Phone shows "T01 · Chairs 1, 2"; server: C1-C4 **Free**; waiter2 locked C1 from another device (held #1001, cancelled after) | before-android-01/02 |
| 2 | Quick Action → T02 → C1, C2 | "Lock chairs 1, 2 - Bill A - Table T02"; no Done; no customer line; server C1-C4 still Free | after-android-01 |
| 3 | Tap a dish before locking | "Lock the chairs first: tap Lock chairs, then add dishes."; cart 0 items | after-android-02 |
| 4 | Lock chairs (double tap) | One held order #1002, "T02 · Bill A · Chairs 1, 2 · 2 guests · Dine-in · #1002"; server C1, C2 Occupied; waiter2's lock of C1 **refused** | after-android-03 |
| 5 | Serving chair C1 before any KOT, Chicken 65, Send | KOT 1 "Table T02 - Bill A - **Serve T02-C1**", line [T02-C1] | after-android-04/05, kot-1002-1.pdf |
| 6 | Quick Action → T02 again (partly seated) | Bill A **Mine**, B/C/D free; tap A → same order #1002; dish for C2 → KOT 2 "T02-C2" | after-android-06, kot-1002-2.pdf |
| 7 | Dish for C1 + C2 | KOT 3 "T02-C1, T02-C2", one line of 1 | after-android-07, kot-1002-3.pdf |
| 8 | Tables entry (unchanged): T03 → C1-C3 → Lock chairs | held #1003, "T03 · Bill A · Chairs 1, 2, 3" | walk log |
| 9 | Quick Action → T04 → lock C1, leave empty; Quick Action → T04 → Bill A; Cancel order | Resume opened the **same** held order (/order/4); after Cancel T04 C1-C4 Free | after-android-08 |
| 10 | **Before (0.3.9)** desktop, held 8-guest order on joined T11+T12 | 1024x768: chips fill the screen, no dish visible | before-desktop-8g-* |
| 11 | 0.3.10 desktop, same order | Summary "Tables T11 + T12 \| Bill A \| 8 guests \| Chairs T11-C1 … T12-C4"; Change chairs opens the capped panel; serving T11 Seat 1 + T12 Seat 2; dishes added; resized 1366 → 1024 → 1920 and switched to dark: summary, cart and serving unchanged; first KOT sent (#1005) | after-desktop-01…06 |
| 12 | Cross-platform: desktop opens T02 | "T02 · Bill A · #1002 · 2 of 4 chairs allocated", C1/C2 Bill A, the Android dishes; Continue order adds 1 Gulab Jamun → KOT 5 "Whole party" | cross-desktop-01/02, kot-1002-5.pdf |
| 13 | Stock (Gulab Jamun exact 20): 2 from Android (for C1, KOT 4) + 1 from desktop | 17 left | kot-1002-4.pdf |
| 14 | Kitchen completes 5 KOTs; Request bill; desktop Billing (opened a cash shift when asked) | One order, one bill: food ₹900.00 + CGST 22.50 + SGST 22.50 = **₹945.00**, paid Cash, INV-202612-000001; T02 C1, C2 PaidSeated, C3, C4 Free | cross-desktop-05/08 |

Rendered checks (test run, light + dark): `render-menu-workspace-*` - at 1024x768 the menu keeps 393 px folded / 233 px open (16 guests,
joined), 1366x768 410 / 250, 1366x768 at 125% (1093x614) 310 / 196, 1920x1080 722 / 492.

## Tests (2026-12-11, five projects one by one, absolute OutDir)
| Project | Total | Passed | Failed | Skipped |
|---|---|---|---|---|
| Domain | 821 | 821 | 0 | 0 |
| Application (incl. 2 new) | 678 | 678 | 0 | 0 |
| Api | 341 | 341 | 0 | 0 |
| Client (incl. 6 new, 2 rewritten, 1 removed) | 595 | 595 | 0 | 0 |
| Desktop (incl. new 5-size render theory) | 888 | 886 | 0 | 2 (`LiveFlowScreenshots`, `ConnectionResilienceTests`: need a live API, skipped as before) |

Client and Desktop were run again on the final commit (the first full run caught an unfinished client test in the working copy).
Checklist (`docs/ops/14`): every row's automated guards are in the projects above and passed. Walked live today: K1, K2, K8, K9,
K10, R1 (Bill B offered on T02's free chairs), R7 (PaidSeated after paying), B3 (double-tap Lock chairs → one held order), B4 (open shift,
cash payment). Not walked live today (unchanged code, automated only): R2-R6, K3-K7, B1, B2, B5.

Release 0.3.10 (`C:\a-personal\release-0.3.10`): server + client installers (`build/publish.ps1 -SkipTests`, tests run as above) and the
release-signed APK (`build/publish-android.ps1`, version code 310). Not done: owner walk on physical phones / venue PCs, thermal print.

# Client UAT — serving chairs, merged-table status and invoices, Add guests visibility — 2026-12-10 (branch `fix/uat-2026-12-10-serving-chairs`, from `fix/merged-table-guests` a5d057ce, version 0.3.9)

The client sent six recordings from real devices (2026-12-10). They were not on this PC, so each defect was reproduced from the written
scenario and from the code path that produced it, fixed at the root with a regression test first, and walked live on an isolated database
(`hotelpos_uat_1210b`, API on :5106) in the real Windows app and the Android app on the `hotelpos_e2e` emulator. The 0.3.8 work (Add guests,
merged tables) was not yet on remote main, so this branch starts from `fix/merged-table-guests`; checkpoint tag
`checkpoint/pre-uat-2026-12-10` marks the starting point. Nothing was reset, reverted or replaced.
**Status: FIXED and VERIFIED LIVE on this PC (Windows app + emulator); owner re-walk on the physical phones/tablets and venue PCs PENDING.**

| ID | Defect | Root cause | Fix | Regression protection |
|---|---|---|---|---|
| SC-01 (P0) | KOT printed both chairs of the party when the waiter picked one chair | `TicketFactory` froze **all** the order's chairs as the KOT header (`ChairsLabelAtCreate`); the dish's own chair (`OrderItem.ChairId`) was never printed anywhere. | Serving destination per dish: `OrderItem.ServingChairIds` + frozen `ServingChairsLabel` ("T01-C1, T02-C1"; migration `Phase51_ServingChairs`, two nullable columns). Each ticket's destination comes from its own dishes: "Serve T01-C1", "Serve: see each dish" (a label on every line) or "Whole party". The party's chairs stay on the ticket as context ("Party chairs 1,2"). Same on the KDS (Windows + Android), KOT PDF, thermal ESC/POS, reprints and additional batches; frozen headers of older tickets are not rewritten; lines that only had `ChairId` are named from that chair. | `Application.Tests/Floor/ServingChairsTests.cs` (6 tests) |
| SC-02 (P0) | Android: one chair only; the picker closed on the first tap | The builder kept a single `_activeItemChairId` and folded the picker on tap; a joined table's chair was looked up on the primary table only. | Tapping the party's chairs toggles them as serving chairs (any joined table, named T01-C1 / T02-C1); the picker stays open; serving bar "Serve next dishes to: …" with **Whole party / Clear / Done · N chairs**. Several chairs share ONE line (quantity, price, packing and stock never multiplied); `OrderItemInput.ServingChairIds` (ChairId kept for older servers). Free chairs and other bills' chairs cannot be picked; seating never changes. | `Client.Tests/ServingChairsComposerTests.cs`, `WaiterScreensTests.CustomerContext.cs` (two tagging tests now expect the picker to stay open until Done and the chair named with its table, as the client asked) |
| SC-03 (P0) | Joined table showed only "Occupied" while the primary showed the order's progress | A companion table carries no order; its stored status is "Occupied" for the party's whole stay. Map, table detail and the live status event showed that stored value. | `SharedPartyStatus`: every member shows the shared order's progress (Preparing, Ready, Billing) on the map, the table detail and the live `TableStatusChanged` event (the primary's change is now announced for its joined tables too). Chairs keep their own occupancy; the amount stays on the primary (counted once); either table opens the same order. | `ServingChairsTests` (joined-tables test: map, detail, chairs, total) |
| SC-04 (P0) | Final invoice of merged tables showed the primary table only | The bill already stored "T01:1,2;T02:1", but the thermal renderer (receipt + invoice) and the PDF detail rows rebuilt the seating from `TableCode` (the primary) + the flat chair numbers ("Table T01 · Chairs 1,2"). An open bill's screen did the same. | Invoice / receipt / KOT documents carry `SeatingChairs` (chairs by table); `SeatingLabel.ForDocument` rebuilds "Tables T01 + T02 - Bill A - Chairs T01: 1,2; T02: 1" and the detail rows list each table's chairs. Finalized bills keep their snapshot (never re-read after departure, unmerge or reprint). | `ServingChairsTests` (pre-payment + final invoice), `Client.Tests/SeatingLabelJoinedTablesTests.cs` |
| SC-05 (P1) | Add guests hard to see on Windows | Low-contrast chips, no per-table grouping, no counts, Confirm text gave no number. | Panel: "Add guests to Bill A · Order #1001 · T01 + T02", stats (existing guests, combined capacity, newly selected, updated total, free left), one section per physical table, chip states by icon + word + colour (On bill / Free / Selected / Taken-reserved-cleaning), legend, "Confirm 2 guests" + Cancel in the fixed bar, pane scrolls; light and dark checked. UI only; allocation unchanged. | `Desktop.Tests/Tables/AddGuestsTests.cs` (+2), `Desktop.Tests/Rendering/ScreenRenderingTests.AddGuests.cs` (light/dark, Confirm visible, no horizontal scroll) |
| Build | Restore failed (NU1903) | Two high-severity advisories published since 0.3.8: `Microsoft.Bcl.Cryptography` 10.0.2 (GHSA-jhxf-6qff-p2jg, via IdentityModel.Tokens) and `Microsoft.Extensions.Validation` 10.0.8 (GHSA-rqwp-67g9-2w53, via Components.Forms). | Both lifted to the patched 10.0.16 in `Directory.Packages.props`; audit stays on. Moderate (warning only, not lifted): Identity.Core 10.0.13, AngleSharp 1.3.0 (test only). | build gate in `docs/ops/14-client-uat-regression-checklist.md` |

## Live walk (2026-12-10, isolated DB `hotelpos_uat_1210b`)
Waiter and admin steps in the real apps where the defect is on screen; kitchen and cashier steps through the API as kitchen1 / cashier1
(the calls their screens make). Read-backs are the server's. Evidence: `evidence/uat-2026-12-10/`.

| # | Scenario | Result | Evidence |
|---|---|---|---|
| 1 | T01 Bill A on C1+C2, dish for C1 | KOT 1001-2 "Table T01 - Bill A - **Serve T01-C1**", line {T01-C1}; KDS card "Serve T01-C1 · Party chairs 1,2" | kot-1001-2.pdf, desktop-01 |
| 2 | Later dish for C2 | KOT 1001-3 "Serve T01-C2", only the new dish; KOT 1001-2 reprint still "T01-C1" | kot-1001-3.pdf |
| 3 | Add guest C3, 2 dishes for C1 + C3 | one line **qty 2, ₹100** (2 × ₹50), "T01-C1, T01-C3", guests 3; KOT 1001-4 "Serve T01-C1, T01-C3" | kot-1001-4.pdf |
| 4 | Whole party dish | KOT 1001-5 "Chairs 1,2,3" (destination = every chair), serve "Whole party" | kot-1001-5.pdf |
| 5 | Invalid chair (T04-C1 for T01's order) | refused "An item is assigned to a chair that does not belong to this order."; nothing added | walk log |
| 6 | Join T05+T06, Bill A on T05 C1-2, add T06-C1, dishes for T06-C1 and T05-C1+T06-C1 | KOT 1002-2 "Tables T05 + T06 - Bill A - Serve: see each dish", lines "Serve T06-C1" / "Serve T05-C1, T06-C1"; party "Chairs T05: 1,2; T06: 1" | kot-1002-2.pdf |
| 7 | Joined status | T05 / T06 tiles both **Preparing** → both **Ready** with the kitchen, both #1002; T06 total blank (counted once); T06 chairs C1 Occupied, C2-C4 Free. Windows map: T07 + T08 both "Preparing", "G3 · #1004 · with T07/T08", seats per table | walk log, desktop-02 |
| 8 | Pre-payment bill → pay → final invoice → departure → reprint | "Tables T05 + T06 - Bill A - Chairs T05: 1,2; T06: 1", stored "T05:1,2;T06:1", guests 3, ₹242.00; INV-202612-000001 the same; reprint after departure identical; tables Available afterwards | invoice-prepay/final/reprint-1002.pdf |
| 9 | Android: Continue #1003 on T02, tap C1 and C2 | picker stays open after the first tap; bar "Serve next dishes to: T02-C1, T02-C2 · Done · 2 chairs"; review line "For T02-C1, T02-C2"; sent → KOT 1003-2 "Serve T02-C1, T02-C2" | android-01, android-03, kot-1003-2.pdf |
| 10 | Android: next batch for C1 only | review "For T02-C1" → KOT 1003-3 "Serve T02-C1", one dish; guests still 2 | android-04, kot-1003-3.pdf |
| 11 | Concurrent allocation: Bill A #1005 and Bill B #1006 on T11 add chair T11-C3 at the same moment | one succeeds (#1005 → C1, C3, 2 guests), the other is refused; #1006 keeps C2 only; no chair held twice | walk log |
| 12 | Windows Add guests on T01 (Bill A C1-C3) | panel "Add guests to Bill A · Order #1001 · T01", 3 existing · 4 capacity · 0 new · 3 total · 1 free, C1-C3 "On bill", C4 "Free", Confirm/Cancel in the bar | desktop-03, addguests-light/dark (render) |

## Tests (full regression on the final code)
Run one project at a time with an absolute OutDir (the solution build trips over the Android workload). On the code of commits 0ae91c32..d065c7aa:
Domain 821/0, Application 676/0, Api 341/0, Desktop 881/0 (+2 skipped, pre-existing), Client 589/1 → the one failure was a test I had
edited (toast now reads "for A-C1"); fixed and the 200 builder/composer/seating tests re-run green. After the last wording change (7ea209f9,
"Serve: see each dish") the KOT/print/seating subsets were re-run: Application 80/0, Api 40/0, Client 69/0. New tests: 6 Application, 3 +
1 rewritten Client screen tests, 3 composer tests, 2 Desktop unit + 1 render test. No expected result was weakened; the two tagging tests
were rewritten to the behaviour the client asked for (picker stays open, chairs named with their table), named in commit d065c7aa.
Permanent regression checklist: `docs/ops/14-client-uat-regression-checklist.md` (run before every release).

## Still open
- Owner re-walk on the physical phones/tablets, venue PCs and the thermal printer (only this PC, the emulator and PDFs were used).
- The six client recordings were not on this PC; please confirm the scenarios above match them.
- Seen during the walk, not changed: joining two **empty** tables leaves the companion "Occupied" and the primary "Available" until an order
  is placed (stored states since Phase 5). Bill split by chair on joined tables still uses bare chair numbers (from 0.3.8).
- Moderate advisories (warnings): Microsoft.Extensions.Identity.Core 10.0.13, AngleSharp 1.3.0 (bUnit tests only).
- Clean-machine install of 0.3.9; Authenticode signing.

## Release 0.3.9
`C:\a-personal\release-0.3.9` (+ `release-0.3.9.zip`; also `artifacts\installers`, `artifacts\android\0.3.9`), built from 7ea209f9 with
`build\publish.ps1 -SkipTests` and `build\publish-android.ps1` (SDK 10.0.300) after the green regression:

| File | SHA-256 |
|---|---|
| HotelPOS-Server-Setup-0.3.9.exe | 9827047b0fa7eebd5c11cda526b2bce33e632ff00f42bc69bd803c84e9f8ed9d |
| HotelPOS-Client-Setup-0.3.9.exe | 04e3baba979b3cbb5c594a7f6bf9b135ad8f2e3a072039fa72ca938a90900e95 |
| android\HotelPOS-Staff-0.3.9-release.apk | 09929f809b8ec0372f0366a4c24c820c4d7d162d1a4c4dc173c08b5922c5e815 |

Verified: server and client assemblies are 0.3.9 and carry the new code ("Serve: see each dish", ServingChairIds, "Party chairs"); the APK
is com.hotelpos.staff 0.3.9 / 309 signed with the same certificate as 0.3.8 (SHA-256 899bebf7…a4fd13), so phones update in place. Database
migration `Phase51_ServingChairs` (two nullable columns) runs on server start. The walk ran on debug builds of the same code.
Do not hand out the 0.3.8 or older installers/APK for this round.


# Client UAT — merged tables, added guests and existing bill — 2026-12-09 (branch `fix/merged-table-guests`, from main 56f45fbe, version 0.3.8)

The client reported three real-device defects on 0.3.7 (merged-table guest allocation on Windows, existing Bill A creating Bill B on
Windows, no way to add guests to an existing group on Android). The three client videos were not on this PC, so each defect was
reproduced from the written scenario in the real 0.3.7 apps against an isolated database before any change (screens
`evidence/uat-2026-12-09-merged/before-*`), fixed at the root, and walked again in the real apps on a second isolated database.
**Status: FIXED and VERIFIED LIVE on this PC; physical phone/tablet and venue-PC re-walk by the owner still PENDING.**

| ID | Root cause (confirmed live on 0.3.7) | Fix |
|---|---|---|
| MT-01 Windows: guests of a merged table could not be seated | The order builder listed the seats of every joined table but `LoadChairs` was given the primary table only, and the send used bare `ChairNumbers` (which the server reads as the primary table's chairs). On a held order the chair picker was hidden and the guest box only changed a number on screen: typed 10 guests on T01+T02 → server kept **4 guests, T01-C1..C4** (`before-02`). Ten guests on two empty joined tables were refused outright: "Table T05 has 4 seats" — the Tables screen counted the primary table's seats only (`before-05`). | Builder loads the chairs of the table and of every table joined to it (authoritative `MergedIntoTableId`, kept in step with the table group), labels them by table (T01-C1 … T02-C6), selects/sends by **physical chair id** (`CreateOrderRequest.ChairIds`), preselects own chairs then free ones table by table. A held (draft) dine-in order shows its chairs ticked and saves a chair/guest change on the server (`POST orders/{id}/chairs/change` with the guest count) before its dishes. The guest limit is the chairs this party may hold; the Tables screen counts the seats of all joined tables. |
| MT-02 Windows: selecting Bill A created Bill B | With Bill A seated and chairs free, the only action was **New order** (always a new order), and the builder's seat chips read **A, B, C, D** — the same letters as bills. Tapping "A ●" tags dishes for seat A; the send created **Bill B #1003** beside Bill A #1002 (`before-03/04`). | Two named actions: **Add guests to Bill A** (same order: tick free chairs of this table or a joined one → one change-chairs call with the new guest count; never a create) and **New customer · Bill B · N free chairs** (an independent order). Seat chips are seat numbers ("Seat 1", "T02 Seat 1" when joined), captioned "Tags dishes for a seat - not a bill"; group summary "T04 · Bill A · #1001 · 2 guests · 2 of 4 chairs allocated · 2 free". |
| MT-03 Android: no Add guests for an existing group | The table page offered Continue order and **Change seats** (release reason Moved) only; Change seats took a chair but the guest count stayed (T07 Bill A: 3 chairs, **2 guests**, `android-before-01/02`). In the order builder the chairs of an existing order only tag dishes. | **Add guests to Bill A** action and sheet: one block per physical table (this one + joined), the bill's own chairs shown as "Bill A", free chairs tappable, reserved/cleaning/other bills disabled; "2 guests + 6 = 8 guests on one bill"; confirm = the same change-chairs call with the guest count. Party summary chip "T11 + T12 · Bill A · #1008 · …". In the builder the existing-order chair button reads **Dish for chair** with a hint that tagging never seats anyone. |
| Server (shared) | `ChangeOrderChairs` never changed the guest count on an add; it accepted adds on an order at the bill. | `ChangeOrderChairsRequest.GuestCount` (optional): chairs and guest count change in one transaction; never fewer guests than chairs held; adds refused once the bill is requested/billed ("Withdraw the bill request before adding guests"); still under the table lock, row version, ownership and edit lock; reserved/cleaning/other-bill/outside-group chairs refused by name; status events for every joined table touched. Joined companions with nobody on their chairs no longer show the party size on their tile. |
| Found during the walk (1) | The bill of a joined party read "Table T05 - Bill A - Chairs 1,2,3,4,5,6" (T06 lost, numbers merged). | `SeatingLabel` keeps chairs per table when they span tables: bill, invoice snapshot, order detail, KOT print and KDS header read **"Tables T05 + T06 - Bill A - Chairs T05: 1-4; T06: 1-6"**; stored as "T05:1,2,3,4;T06:1,2,3,4,5,6" (one table unchanged, "1,2"); length-guarded for the 64/100-char columns. Historical invoices are not rewritten (only bills stamped from now on). |
| Found during the walk (2) | Android: continuing an order of joined tables, the header read "Table T11 - Bill A - Chairs 1,2,3,4,5,6" and the customer line "Chairs 1, 1, 2, 2, 3, 3, 4, 4, 5, 6" (two chairs numbered 1 on two tables). | The phone builds both from the order's chairs named by table (same `SeatingLabel`): "Chairs T11: 1-4; T12: 1-6". |
| Found during the walk (3) | Desktop: Confirm in the Add guests panel scrolled out of view; the seat-chip row ran off the screen on joined tables; a just-joined empty table's tile said "4 / 4 guests" (0/4 seated). | Confirm / Cancel adding guests sit in the fixed action bar; seat chips wrap; an empty joined table shows its seats, not the party size. |

Dish seat tags (A/B/C/D) are untouched as data (`SeatCode` T01A stays); only their label changed, so splitting a bill by seat, KOTs and history
read as before.

## Live walk (2026-12-09, evening)
Before: 0.3.7 binaries (`scratch-uat/build-api2`, `build-desktop2`, phone debug build of 0.3.7) on DB `hotelpos_uat_1210_before`, :5104.
After: this branch on DB `hotelpos_uat_1210_after`, :5105 (T02 and T06 set to six chairs; Dosa ₹50 and Idli ₹40 added to a Tiffin
category). Windows through UI Automation (PrintWindow captures; a few menu tiles clicked by position where UIA did not expose them),
Android 0.3.8-debug on the `hotelpos_e2e` emulator through CDP. Kitchen and cashier steps on other devices went through the API as
kitchen1 / cashier1 (the calls their screens make); everything a waiter or admin does at a table was done in the apps.

| # | Scenario (prompt §7) | Result (server read-back) | Screens |
|---|---|---|---|
| 1 | Empty T05 (4) + T06 (6) joined, ten guests, one order | Desktop New order shows T05-C1…T06-C6 all ticked → #1002 Bill A, **10 guests, 10 chairs on both tables**, 4 Dosa + 6 Idli, KOT 1002-1 | after-01 |
| 2 | Held four-guest order, merge a six-chair table, ten guests | T01 occupied 4 → Merge T02 → Open order: own chairs ticked, T02 chairs added → Save draft → **#1003 same order, 10 guests, T01-C1..4 + T02-C1..6** | after-02 (0.3.7: kept 4 guests, before-01/02) |
| 3 | Submitted order, merge another table, add guests, more food | T04 Bill A #1001 (submitted) → Merge T08 → Add guests to Bill A → T08-C1, C2 → **6 guests on T04 + T08, same #1001** | after-11 |
| 4 | Guests on either physical table, unique chair ids | every add/send names chair ids; T01-C1 and T02-C1 both held by #1003 | after-02, after-12 |
| 5 | Either joined table reaches the same order | Desktop T02 / T06 tiles name the primary's order (G2 · #1003 · with T01); phone: opening companion **T12 shows order #1008** ("Tables T11 + T12 - Bill A - Chairs T11: 1-4; T12: 1-6") with Continue order, and Go to T11 lands on the same party | after-03b, android-after-07 |
| 6 | Table with Bill A on C1/C2: add C3/C4 to Bill A | T04 → **Add guests to Bill A** → C3, C4 → Confirm → **#1001 Bill A, 4 guests, C1–C4; no Bill B** | after-03b/04/05 (0.3.7: Bill B #1003 created, before-03/04) |
| 7 | Same arrangement, explicit Bill B | T03 Bill A #1004 (C1, C2) → **New customer · Bill B · 2 free chairs** → #1005 **Bill B, C3/C4 only**, own KOT; #1004 untouched | after-07 |
| 8 | Add guests without food | #1001 4 guests after Add guests, items/KOTs unchanged (2 Idli, KOT 1001-1) | after-05 |
| 9 | Add guests, then another KOT | Continue order on #1001: no chair picker, "Table T04 - Bill A - Chairs 1,2,3,4" → +2 Dosa → **KOT 1001-2, same order**; phone: #1008 +1 Idli → KOT 1008-2 | after-06, android-after-04/05 |
| 10 | Three joined tables | T14 + 01 + 02 (6+6+5) → 14 guests → #1009, **14 chairs over three tables, 3 left free** | after-12 |
| 11 | Occupied / reserved / cleaning chairs refused | Desktop and phone panels disable them; server refuses another bill's chair (ChairConflict naming T01-C2), cleaning ("being cleaned"), a table outside the group, adds at the bill — nothing changes (Application tests) | after-04, android-after-02 |
| 12 | Two terminals, same chair at once | T07 Bill A and Bill B add T07-C3 simultaneously → **one wins (Bill A, 2 guests), the other refused, Bill B unchanged** | race-chair-5105.txt |
| 13 | Combined bill | #1002: 4 Dosa ₹200 + 6 Idli ₹240 = **subtotal ₹440**, tax ₹22, **₹462**, one bill, every line once; label "Tables T05 + T06 - Bill A - Chairs T05: 1-4; T06: 1-6" | bill-t05.txt, pay-t05.txt |
| 14 | Payment, handover, departure across joined tables | ₹462 cash → INV-202612-000001 Settled; all 10 chairs **PaidSeated** on both tables → Desktop **Mark departed** → T05 and T06 Available, all chairs Free | after-08/09 |
| 15 | Unrelated customers unaffected | T03 (A + B), T04, T07 parties unchanged through every step above | pay-t05 read-back |
| 16 | Restart, persisted group and chairs | API restarted twice and Desktop restarted mid-walk: T01 + T02 · Bill A · #1003 · 10 guests · 10 of 10 chairs | after-10 |
| 17 | Create on Android, extend on Windows, complete through kitchen and cashier | Phone: T13 Lock chairs 1, 2 · Bill A → #1010 2 Dosa → Windows: Add guests C3/C4 (4 guests) + Continue → KOT 1010-2 → kitchen ready/pickup → cashier ₹147 INV-202612-000002 → phone opens the paid group from its chair → **Mark departed → T13 free** | android-after-06, after-13/14, x-complete.txt |
| A | Android Add guests on joined tables | T11 + T12, Bill A #1008 (4 on T11): sheet shows both tables, "4 guests + 6 = 10 guests on one bill" → **10 guests, T11-C1..4 + T12-C1..6, same #1008** | android-after-01/02/03 (0.3.7: android-before-01/02) |

Earlier fixes re-checked in this walk: Send to kitchen default and Bill & send kept (builder footer); additional KOTs (1001-2, 1008-2, 1010-2);
PaidSeated until departure (14, 17); takeaway/delivery visibility, separate kitchen/payment states, delivery details and item customization
are covered by the unchanged suites below.

## Tests
Full regression on the final code, each project on its own: **Domain 821, Application 670, Api 341, Client 586, Desktop 878 (+2 skipped)
= 3,296 passed, 0 failed**. New: Application `AddGuestsToBillTests` (8: Bill A takes C3/C4 → same order, 4 guests, next KOT; joined
T01 + T02 four → ten guests, one combined bill, label, stored chairs and per-KOT chairs; guest count vs chairs; other bill / outside the group /
cleaning refused; refused at the bill; stale row version; two terminals one chair; PaidSeated across both tables then departure, bystander
untouched); Desktop `MergedTableGuestsTests` (7, builder chairs of joined tables, chair ids in the request, held-order save sends
change-chairs then ReplaceItems with the new row version, seat labels) and `AddGuestsTests` (5, the Tables-screen commands and request
payloads, joined capacity); Client `WaiterScreensTests.AddGuests` (2, sheet and request body), `JoinedContext` (1) and
`SeatingLabelJoinedTablesTests` (4). Updated: the screen-rendering seat-chip test and UAT-01's "New order" text now expect the new labels.
The first regression run caught those two plus a comment that the token test read as a colour; fixed and re-run green.

## Release 0.3.8
`C:\a-personal\release-0.3.8` (also `artifacts\installers`, `artifacts\android\0.3.8`), built with `build\publish.ps1 -SkipTests` and
`build\publish-android.ps1` after the green regression:

| File | SHA-256 |
|---|---|
| HotelPOS-Server-Setup-0.3.8.exe | 3465628d7f17d321687a6d5c769dfc82a12ec8aa5aca64c95b09003c1e0bad13 |
| HotelPOS-Client-Setup-0.3.8.exe | 04bb1d3139ada8c02b9292f3a95719e3ec8dd5a09884e6ec496b37606e03910d |
| android\HotelPOS-Staff-0.3.8-release.apk | 09b87e6af3e21fad42d97caaceed3f29a42f71d4299ee2476d57fa2abe9e9ca6 |

Verified: server and desktop assemblies are 0.3.8 and carry the new strings ("Withdraw the bill request before adding guests", "Add
guests", "Confirm guests", "New customer", "Tags dishes for a seat"); the APK is com.hotelpos.staff 0.3.8 / 308, signed with the same
certificate as 0.3.7 (SHA-256 899bebf7…a4fd13) so phones update in place; the installed release APK shows "Add guests to Bill A" and the
party summary on T11 (`android-release-0.3.8-T11-add-guests`). The walk itself ran on debug builds of the same commit. Build note: Visual
Studio added SDKs 10.0.404 and 11.0.100 today; the Android workload is registered for 10.0.300 only, so the APK was built with 10.0.300
pinned from a scratch folder (repository `global.json` unchanged).

## Still open
- Owner re-walk on the physical phones, tablets and venue PCs (only the emulator and this PC were used); the three client videos were not
  available here, so the scenarios were reproduced from the written description.
- Clean-machine install of 0.3.8; Authenticode signing; thermal printer and cash drawer; GST policy; Dependabot log (unchanged from 0.3.7).
- Splitting the bill of a joined party by chair still stamps the old bare-number label on the split parts (combined bills, KOTs and the
  order are per table); bills stamped before 0.3.8 keep their old label (history is never rewritten).
- Seat tags of a joined party are offered for the first N seats by guest count, as before.

---

# Client UAT — takeaway/delivery status and order lifecycle — 2026-12-09 (branch `fix/takeaway-lifecycle-status`, from main 84046cdc)

The client reported two real-device defects on 0.3.6. Both were reproduced in the real 0.3.6 Windows app against an isolated database
before any change (screens `evidence/uat-2026-12-09/before-*`), fixed at the root, and walked again in the real apps (Windows through UI
Automation, Android emulator through CDP) on a second isolated database. **Status: FIXED and VERIFIED LIVE on this PC; physical
phone/tablet and venue-PC re-walk by the owner still PENDING.** Nothing here is marked closed on a unit test alone.

| ID | Root cause | Fix | Before → after (live) |
|---|---|---|---|
| UAT-06 (P0) Paid takeaway/delivery vanished from My Orders and Orders while the kitchen still had it | `ListActiveOrders` dropped every `Paid` order. Since BD-04b payment never closes kitchen tickets: a Paid order stays Paid until its last ticket is picked up / handed over / served, and only then `KitchenSync` closes it as Completed. So "Paid" meant "money in, food maybe not out", and those orders were invisible. Android's Completed tab made the mirror mistake (every Paid order counted as finished). | One server definition, `OperationalOrders` (SQL) = `OrderProgress.IsOperationallyActive` (Contracts): an order is Active until Completed/Cancelled, and a Paid order only while one of its kitchen tickets is still open (New, Preparing, or Ready and not handed over). `GET api/orders/active` uses it; `GET api/orders` gains `scope=Active/History` and `search` (order no., customer name/phone, table) with the same rule, paged, History newest-closed first, `mine=true` keeps My Orders' ownership. Both clients' Completed/History use the server scope. | 0.3.6: #1001 paid with its ticket New → Orders "0 active orders", My Orders "0 active orders", Kitchen Display still shows TA-1001 New (`before-04/05/06`). After: paid takeaway/delivery stays Active through New → Preparing → Ready, leaves Active only on handover, then appears in History (`after-05/07/09/14/17`). |
| UAT-07 (P1) A new takeaway showed "Bill requested" instead of "Sent to kitchen" | `OrderBuilderViewModel.BillOnSend => NewOrder && IsTakeaway`: every takeaway send also called `BillTakeawayAsync` → `RequestBill`, and jumped to Billing. | Default is **Send to kitchen** (full-width primary). **Bill & send** is a separate, explicit button for a new takeaway *or* delivery (advance payment); the Quick bill counter-sale screen still bills with its one button. The choice lasts for that send (and its automatic retry) only. Page subtitle reworded. | 0.3.6: builder offers only "Bill & send to kitchen"; the order lands as **Bill requested** (`before-01/03`). After: Save draft · Bill & send / **Send to kitchen** (`after-01`); the order shows **Sent to kitchen · Unpaid** (`after-02`); Bill & send generates the bill and opens the counter (`after-12/13`). |
| Found while fixing (scenario I) | A payment and the hand-over of the last ticket at the same moment could both miss the close: the payment saw a ticket still open, the kitchen saw the order still Billed → order stuck **Paid** forever with nothing in the kitchen. | Bill commands (after the bill lock) and kitchen-ticket / serve commands lock the order row (`SELECT … FOR UPDATE`, table row first for a dine-in, the order the seating commands use). Whichever commits second sees the other and closes the order. | 0.3.6 server, 5 simultaneous pay+handover rounds: round 1 left #1002 **Paid** with its ticket Completed (`race-5104-old.txt`). After: 5/5 rounds Completed, 1 payment, 1 invoice each (`race-5105.txt`); Application test `PaymentAndLastHandover_AtTheSameMoment_CloseTheOrderOnce` fails with the lock disabled and passes with it. |

## Separate statuses (requirement 3)
`OrderSummaryDto` now carries, derived on the server from the authoritative tickets and bills in two grouped queries per page (no N+1):
`KitchenStatus` (least advanced open ticket: New → "Sent to kitchen", Preparing, Ready, Completed → "Served" dine-in / "Handed over"
packed), `TicketCount/OpenTicketCount/ReadyTicketCount`, `FulfillmentState` (Pending, AwaitingCollection → "Ready to serve" / "Awaiting
collection" / "Awaiting rider", HandedOver), `PaymentState` (Unpaid, BillRequested, PartiallyPaid, Paid, Refunded — from the bills'
settled state, paid amount and refund status), `BillTotal`, `PaidAmount`, `BalanceDue`, `ClosedAtUtc`. Nothing is stored; nothing is
inferred from the lifecycle `Status` alone. Labels/tones/icons come from the one `StatusPresentation` map both clients use. New fields are
additive (older clients ignore them; the phone card falls back to `Status` when a server sends none).

## Order workspace (requirement 4)
**Orders (Desktop):** Active | Completed / history chips; channel chips; search (order, table, customer, phone — server-side in History);
columns # · CHANNEL badge · TABLE / CUSTOMER · items · total (bill total once billed) · KITCHEN badge · PAYMENT badge · time (elapsed, or
close time in History); History paged 50 per page. Pane: channel, kitchen, payment and handover badges, balance still due, customer and
address, every KOT with its state ("Handed over" for packed orders), items, bill total; **Continue order** (permitted roles, not in
History), **Bill now / Open bill** only while money is owed, **Hand over** (kitchen.handover — cashier/manager; never Admin, whose kitchen
view stays read-only), **Receipt** (opens Closed Bills searched for that order on its day). **My Orders (Desktop):** same scopes,
channel chips and search over the user's own orders (`mine=true` in History); cards with channel/kitchen/payment badges, customer, "1 of 2
KOTs ready or out", total and "₹68.00 due", Hand over / Bill / Receipt buttons. **Android My Orders:** Kitchen and Payment states on every
card, customer, bill total and amount due, the 4-step timeline driven by the kitchen state (a paid order still cooking used to draw all
steps done), Completed tab from the server's History scope. Live refresh: both Desktop lists reload through the coalescing
`RefreshCoordinator` on order, bill, payment and kitchen-ticket (created/updated/handed-over) events; a load requested mid-load runs once
more instead of being dropped.

Found during the walk and fixed: the Orders pane went blank after any live refresh (the grid pushed a null selection while the rows were
rebuilt — pre-existing, made visible by the extra kitchen events); History reloaded endlessly once opened (clearing the chip lists pushed a
null channel that triggered another History load — caught by UI Automation timing out, now pinned by a test that plays the ListBox's part);
"1 items · 1 guests"; clipped columns with the pane open; "Send to kitchen" clipped beside Bill & send.

## Live walk (2026-12-09)
Before: 0.3.6 binaries (`scratch-uat/api`, `scratch-uat/desktop`) on DB `hotelpos_uat_1209_before`, :5104. After: this branch on DB
`hotelpos_uat_1209_after`, :5105; WPF app via UI Automation (window captured with PrintWindow), Android 0.3.7-debug on the
`hotelpos_e2e` emulator via CDP. Kitchen, cashier and waiter steps that happen on other devices went through the API as those staff
(kitchen1, cashier1, waiter1) — the same calls their screens make — while the Desktop screen stayed open untouched, so each capture also
shows the live refresh (G).

| # | Scenario | Result (server read-back → screen) |
|---|---|---|
| A | Takeaway → Send to kitchen → Accept → Preparing → Ready → Payment → Handover | #1001 Submitted/New/Unpaid → Preparing → Ready (Awaiting collection) → Paid, still **Active** → handed over → Completed, gone from Active (`after-01..06`) |
| B | Takeaway → Send → **paid before preparation** → kitchen → handover | #1002 Paid with ticket New **stays Active** → Ready → handed over → Completed (`after-07/08`) |
| C | Delivery → Send → payment → kitchen → Ready → rider handover | #1005 (Meena R) Paid + New stays Active → Ready "Awaiting rider" → handed over → Completed; found in History by phone 9876500011 (`after-09..11, 20a`) |
| D | Takeaway → **Bill & send** → bill → payment | #1006: bill generated, counter opened; no shift → open shift → cash ₹168 → INV-202612-000004; order Paid, ticket still New, **Active** (`after-12..14`) |
| E | Partially paid, food handed over | #1003 handed over, ₹100 of ₹168 → **Active**, "Partially paid", "₹68.00 due", Bill offered (`after-18, after-22`) |
| F | Two KOT batches, paid while one still cooks | #1007: 1007-1 Handed over, 1007-2 Preparing, Paid ₹504 → **Active**, Kitchen "Preparing", "1 of 2 KOTs ready or out" (`after-17, after-22`) |
| G | Lists update automatically after each transition | every A–F capture taken with the screen untouched after the API step; My Orders/Orders and the phone reloaded on their own |
| H | Reopen completed orders through History | Orders → Completed / history: 10 orders newest-closed first (`after-19`); #1005 pane: customer, address, KOT 1005-1 Handed over, bill ₹336 → **Receipt** → Closed Bills INV-202612-000003 (`after-20, after-21`); My Orders → Completed (`after-23`) |
| I | Simultaneous kitchen completion and payment | takeaway pay ∥ counter handover ×5 → 5/5 one payment, one invoice, Completed (`race-5105.txt`); dine-in pay ∥ waiter pickup ×4 → 4/4 one payment, Completed, table still Occupied, no deadlock (`race-dinein-5105.txt`); old server left 1 of 5 stuck Paid (`race-5104-old.txt`) |
| J | Dine-in PaidSeated and explicit departure | #1013 on T01 chairs 1–2: picked up + paid → order Completed, T01 **Occupied, "2/4 seated"** (payment released nothing) (`after-16`) → Mark departed → T01 Available |
| Android | Phone My Orders (waiter1), 0.3.7-debug on the emulator | #1015 Kitchen Ready · Payment Partially paid · ₹68.00 due; #1014 Kitchen Preparing · Payment Paid (still Active); #1017 delivery Sent to kitchen · Unpaid with customer; Completed tab: #1016 Handed over · Paid, #1013 dine-in (`android-*`) |

Kitchen-side transitions also refreshed the phone on its own: #1014 went Preparing → Ready while the phone sat on My Orders
(`android-03-live-update-1014-ready`). `android-before-timeline-fix-*` shows the card timeline drawing every step done for a paid order
still cooking (found on the phone, fixed: the steps follow the kitchen state).

Not walked live: the builder's Delivery tab could not be switched through UI Automation (RadioButton `Select()` was ignored), so the
scenario-C delivery was created through the API as admin; the delivery builder path itself was walked in the 2026-12-08 pass (UAT-03).
The walk ran on debug builds of this branch; the release builds below were made after the last code change and checked for the
corrected source.

## Regression
Domain 821 · Application 662 · Api 341 · Client 579 · Desktop 866 (+2 skipped) = **3,269 passed, 0 failed, 2 skipped** (each project
separately, after the last code change). New tests: Application `OperationalVisibilityTests` ×8 (A–F, H, History ownership, Active
scope = active endpoint, the pay ∥ handover race — fails with the lock disabled); Desktop `OrderStatusRowTests` ×6 and builder tests
(Send never bills; Bill & send bills, takeaway and delivery; dine-in has no Bill & send; History loads once while the chip lists push a
null selection); Client `OrderProgressTests` ×12 (derivation rules, every new status mapped, phone card states, due, timeline).
Updated: the phone Completed-tab test now expects the server's History scope.

## Still open
Owner re-walk on physical phones/tablets and venue PCs · clean-machine install of 0.3.7 · items from earlier passes (Authenticode,
thermal printer, cash drawer, GST policy, Dependabot log).

## Release 0.3.7 (`C:\a-personal\release-0.3.7`, built from this branch after the last code change)
| File | SHA-256 |
|---|---|
| HotelPOS-Server-Setup-0.3.7.exe | 8deb028cdc9bd242bfd2e02c583c67bc6d23111746f0a75919174d93f043d674 |
| HotelPOS-Client-Setup-0.3.7.exe | 07f9ffee2eeec2870c891bd7e3ca5ad25bc66e7f01dcef9d095dfeb7f3b294b6 |
| android/HotelPOS-Staff-0.3.7-release.apk (com.hotelpos.staff 0.3.7 / 307) | 1e0b72b9498de883f9ecebe2193f7bb02d0f9f1940e43d7c9e5c25c453fb1bee |

Source check: published API and Desktop assemblies report 0.3.7 and contain code that exists only in this fix (`OperationalOrders`,
`StampProgressAsync`, `LockOrderAsync`, `OrderPaymentState`, `BillAndSendCommand`, "Completed / history", "Awaiting collection"); the
Client.Shared build packed into the APK contains `GetOrderHistoryAsync` and the card's `order-kitchen` state. APK signed with the same
release certificate as 0.3.5/0.3.6 (SHA-256 899bebf7…a4fd13), so phones update in place. The installers have not been run on a clean
machine in this pass.

---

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
