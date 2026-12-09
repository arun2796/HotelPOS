# Client UAT â merged tables, added guests and existing bill â 2026-12-09 (branch `fix/merged-table-guests`, from main 56f45fbe, version 0.3.8)

The client reported three real-device defects on 0.3.7 (merged-table guest allocation on Windows, existing Bill A creating Bill B on
Windows, no way to add guests to an existing group on Android). The three client videos were not on this PC, so each defect was
reproduced from the written scenario in the real 0.3.7 apps against an isolated database before any change (screens
`evidence/uat-2026-12-09-merged/before-*`), fixed at the root, and walked again in the real apps on a second isolated database.
**Status: FIXED and VERIFIED LIVE on this PC; physical phone/tablet and venue-PC re-walk by the owner still PENDING.**

| ID | Root cause (confirmed live on 0.3.7) | Fix |
|---|---|---|
| MT-01 Windows: guests of a merged table could not be seated | The order builder listed the seats of every joined table but `LoadChairs` was given the primary table only, and the send used bare `ChairNumbers` (which the server reads as the primary table's chairs). On a held order the chair picker was hidden and the guest box only changed a number on screen: typed 10 guests on T01+T02 â server kept **4 guests, T01-C1..C4** (`before-02`). Ten guests on two empty joined tables were refused outright: "Table T05 has 4 seats" â the Tables screen counted the primary table's seats only (`before-05`). | Builder loads the chairs of the table and of every table joined to it (authoritative `MergedIntoTableId`, kept in step with the table group), labels them by table (T01-C1 â¦ T02-C6), selects/sends by **physical chair id** (`CreateOrderRequest.ChairIds`), preselects own chairs then free ones table by table. A held (draft) dine-in order shows its chairs ticked and saves a chair/guest change on the server (`POST orders/{id}/chairs/change` with the guest count) before its dishes. The guest limit is the chairs this party may hold; the Tables screen counts the seats of all joined tables. |
| MT-02 Windows: selecting Bill A created Bill B | With Bill A seated and chairs free, the only action was **New order** (always a new order), and the builder's seat chips read **A, B, C, D** â the same letters as bills. Tapping "A â" tags dishes for seat A; the send created **Bill B #1003** beside Bill A #1002 (`before-03/04`). | Two named actions: **Add guests to Bill A** (same order: tick free chairs of this table or a joined one â one change-chairs call with the new guest count; never a create) and **New customer Â· Bill B Â· N free chairs** (an independent order). Seat chips are seat numbers ("Seat 1", "T02 Seat 1" when joined), captioned "Tags dishes for a seat - not a bill"; group summary "T04 Â· Bill A Â· #1001 Â· 2 guests Â· 2 of 4 chairs allocated Â· 2 free". |
| MT-03 Android: no Add guests for an existing group | The table page offered Continue order and **Change seats** (release reason Moved) only; Change seats took a chair but the guest count stayed (T07 Bill A: 3 chairs, **2 guests**, `android-before-01/02`). In the order builder the chairs of an existing order only tag dishes. | **Add guests to Bill A** action and sheet: one block per physical table (this one + joined), the bill's own chairs shown as "Bill A", free chairs tappable, reserved/cleaning/other bills disabled; "2 guests + 6 = 8 guests on one bill"; confirm = the same change-chairs call with the guest count. Party summary chip "T11 + T12 Â· Bill A Â· #1008 Â· â¦". In the builder the existing-order chair button reads **Dish for chair** with a hint that tagging never seats anyone. |
| Server (shared) | `ChangeOrderChairs` never changed the guest count on an add; it accepted adds on an order at the bill. | `ChangeOrderChairsRequest.GuestCount` (optional): chairs and guest count change in one transaction; never fewer guests than chairs held; adds refused once the bill is requested/billed ("Withdraw the bill request before adding guests"); still under the table lock, row version, ownership and edit lock; reserved/cleaning/other-bill/outside-group chairs refused by name; status events for every joined table touched. Joined companions with nobody on their chairs no longer show the party size on their tile. |
| Found during the walk (1) | The bill of a joined party read "Table T05 - Bill A - Chairs 1,2,3,4,5,6" (T06 lost, numbers merged). | `SeatingLabel` keeps chairs per table when they span tables: bill, invoice snapshot, order detail, KOT print and KDS header read **"Tables T05 + T06 - Bill A - Chairs T05: 1-4; T06: 1-6"**; stored as "T05:1,2,3,4;T06:1,2,3,4,5,6" (one table unchanged, "1,2"); length-guarded for the 64/100-char columns. Historical invoices are not rewritten (only bills stamped from now on). |
| Found during the walk (2) | Android: continuing an order of joined tables, the header read "Table T11 - Bill A - Chairs 1,2,3,4,5,6" and the customer line "Chairs 1, 1, 2, 2, 3, 3, 4, 4, 5, 6" (two chairs numbered 1 on two tables). | The phone builds both from the order's chairs named by table (same `SeatingLabel`): "Chairs T11: 1-4; T12: 1-6". |
| Found during the walk (3) | Desktop: Confirm in the Add guests panel scrolled out of view; the seat-chip row ran off the screen on joined tables; a just-joined empty table's tile said "4 / 4 guests" (0/4 seated). | Confirm / Cancel adding guests sit in the fixed action bar; seat chips wrap; an empty joined table shows its seats, not the party size. |

Dish seat tags (A/B/C/D) are untouched as data (`SeatCode` T01A stays); only their label changed, so splitting a bill by seat, KOTs and history
read as before.

## Live walk (2026-12-09, evening)
Before: 0.3.7 binaries (`scratch-uat/build-api2`, `build-desktop2`, phone debug build of 0.3.7) on DB `hotelpos_uat_1210_before`, :5104.
After: this branch on DB `hotelpos_uat_1210_after`, :5105 (T02 and T06 set to six chairs; Dosa â¹50 and Idli â¹40 added to a Tiffin
category). Windows through UI Automation (PrintWindow captures; a few menu tiles clicked by position where UIA did not expose them),
Android 0.3.8-debug on the `hotelpos_e2e` emulator through CDP. Kitchen and cashier steps on other devices went through the API as
kitchen1 / cashier1 (the calls their screens make); everything a waiter or admin does at a table was done in the apps.

| # | Scenario (prompt Â§7) | Result (server read-back) | Screens |
|---|---|---|---|
| 1 | Empty T05 (4) + T06 (6) joined, ten guests, one order | Desktop New order shows T05-C1â¦T06-C6 all ticked â #1002 Bill A, **10 guests, 10 chairs on both tables**, 4 Dosa + 6 Idli, KOT 1002-1 | after-01 |
| 2 | Held four-guest order, merge a six-chair table, ten guests | T01 occupied 4 â Merge T02 â Open order: own chairs ticked, T02 chairs added â Save draft â **#1003 same order, 10 guests, T01-C1..4 + T02-C1..6** | after-02 (0.3.7: kept 4 guests, before-01/02) |
| 3 | Submitted order, merge another table, add guests, more food | T04 Bill A #1001 (submitted) â Merge T08 â Add guests to Bill A â T08-C1, C2 â **6 guests on T04 + T08, same #1001** | after-11 |
| 4 | Guests on either physical table, unique chair ids | every add/send names chair ids; T01-C1 and T02-C1 both held by #1003 | after-02, after-12 |
| 5 | Either joined table reaches the same order | Desktop T02 / T06 tiles name the primary's order (G2 Â· #1003 Â· with T01); phone: opening companion **T12 shows order #1008** ("Tables T11 + T12 - Bill A - Chairs T11: 1-4; T12: 1-6") with Continue order, and Go to T11 lands on the same party | after-03b, android-after-07 |
| 6 | Table with Bill A on C1/C2: add C3/C4 to Bill A | T04 â **Add guests to Bill A** â C3, C4 â Confirm â **#1001 Bill A, 4 guests, C1âC4; no Bill B** | after-03b/04/05 (0.3.7: Bill B #1003 created, before-03/04) |
| 7 | Same arrangement, explicit Bill B | T03 Bill A #1004 (C1, C2) â **New customer Â· Bill B Â· 2 free chairs** â #1005 **Bill B, C3/C4 only**, own KOT; #1004 untouched | after-07 |
| 8 | Add guests without food | #1001 4 guests after Add guests, items/KOTs unchanged (2 Idli, KOT 1001-1) | after-05 |
| 9 | Add guests, then another KOT | Continue order on #1001: no chair picker, "Table T04 - Bill A - Chairs 1,2,3,4" â +2 Dosa â **KOT 1001-2, same order**; phone: #1008 +1 Idli â KOT 1008-2 | after-06, android-after-04/05 |
| 10 | Three joined tables | T14 + 01 + 02 (6+6+5) â 14 guests â #1009, **14 chairs over three tables, 3 left free** | after-12 |
| 11 | Occupied / reserved / cleaning chairs refused | Desktop and phone panels disable them; server refuses another bill's chair (ChairConflict naming T01-C2), cleaning ("being cleaned"), a table outside the group, adds at the bill â nothing changes (Application tests) | after-04, android-after-02 |
| 12 | Two terminals, same chair at once | T07 Bill A and Bill B add T07-C3 simultaneously â **one wins (Bill A, 2 guests), the other refused, Bill B unchanged** | race-chair-5105.txt |
| 13 | Combined bill | #1002: 4 Dosa â¹200 + 6 Idli â¹240 = **subtotal â¹440**, tax â¹22, **â¹462**, one bill, every line once; label "Tables T05 + T06 - Bill A - Chairs T05: 1-4; T06: 1-6" | bill-t05.txt, pay-t05.txt |
| 14 | Payment, handover, departure across joined tables | â¹462 cash â INV-202612-000001 Settled; all 10 chairs **PaidSeated** on both tables â Desktop **Mark departed** â T05 and T06 Available, all chairs Free | after-08/09 |
| 15 | Unrelated customers unaffected | T03 (A + B), T04, T07 parties unchanged through every step above | pay-t05 read-back |
| 16 | Restart, persisted group and chairs | API restarted twice and Desktop restarted mid-walk: T01 + T02 Â· Bill A Â· #1003 Â· 10 guests Â· 10 of 10 chairs | after-10 |
| 17 | Create on Android, extend on Windows, complete through kitchen and cashier | Phone: T13 Lock chairs 1, 2 Â· Bill A â #1010 2 Dosa â Windows: Add guests C3/C4 (4 guests) + Continue â KOT 1010-2 â kitchen ready/pickup â cashier â¹147 INV-202612-000002 â phone opens the paid group from its chair â **Mark departed â T13 free** | android-after-06, after-13/14, x-complete.txt |
| A | Android Add guests on joined tables | T11 + T12, Bill A #1008 (4 on T11): sheet shows both tables, "4 guests + 6 = 10 guests on one bill" â **10 guests, T11-C1..4 + T12-C1..6, same #1008** | android-after-01/02/03 (0.3.7: android-before-01/02) |

Earlier fixes re-checked in this walk: Send to kitchen default and Bill & send kept (builder footer); additional KOTs (1001-2, 1008-2, 1010-2);
PaidSeated until departure (14, 17); takeaway/delivery visibility, separate kitchen/payment states, delivery details and item customization
are covered by the unchanged suites below.

## Tests
Full regression on the final code, each project on its own: **Domain 821, Application 670, Api 341, Client 586, Desktop 878 (+2 skipped)
= 3,296 passed, 0 failed**. New: Application `AddGuestsToBillTests` (8: Bill A takes C3/C4 â same order, 4 guests, next KOT; joined
T01 + T02 four â ten guests, one combined bill, label, stored chairs and per-KOT chairs; guest count vs chairs; other bill / outside the group /
cleaning refused; refused at the bill; stale row version; two terminals one chair; PaidSeated across both tables then departure, bystander
untouched); Desktop `MergedTableGuestsTests` (7, builder chairs of joined tables, chair ids in the request, held-order save sends
change-chairs then ReplaceItems with the new row version, seat labels) and `AddGuestsTests` (5, the Tables-screen commands and request
payloads, joined capacity); Client `WaiterScreensTests.AddGuests` (2, sheet and request body), `JoinedContext` (1) and
`SeatingLabelJoinedTablesTests` (4). Updated: the screen-rendering seat-chip test and UAT-01's "New order" text now expect the new labels.
The first regression run caught those two plus a comment that the token test read as a colour; fixed and re-run green.

## Release 0.3.8
`C:-personalelease-0.3.8` (also `artifactsinstallers`, `artifactsndroid .3.8`), built with `buildpublish.ps1 -SkipTests` and
`buildpublish-android.ps1` after the green regression:

| File | SHA-256 |
|---|---|
| HotelPOS-Server-Setup-0.3.8.exe | 3465628d7f17d321687a6d5c769dfc82a12ec8aa5aca64c95b09003c1e0bad13 |
| HotelPOS-Client-Setup-0.3.8.exe | 04bb1d3139ada8c02b9292f3a95719e3ec8dd5a09884e6ec496b37606e03910d |
| androidHotelPOS-Staff-0.3.8-release.apk | 09b87e6af3e21fad42d97caaceed3f29a42f71d4299ee2476d57fa2abe9e9ca6 |

Verified: server and desktop assemblies are 0.3.8 and carry the new strings ("Withdraw the bill request before adding guests",
"Add guests", "Confirm guests", "New customer", "Tags dishes for a seat"); the APK is com.hotelpos.staff 0.3.8 / 308, signed with the same
certificate as 0.3.7 (SHA-256 899bebf7…a4fd13) so phones update in place, and the installed release APK shows "Add guests to Bill A" and the party
summary on T11 (`android-release-0.3.8-T11-add-guests`). The walk itself ran on debug builds of the same commit. Build note: Visual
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

# Client UAT â takeaway/delivery status and order lifecycle â 2026-12-09 (branch `fix/takeaway-lifecycle-status`, from main 84046cdc)

The client reported two real-device defects on 0.3.6. Both were reproduced in the real 0.3.6 Windows app against an isolated database
before any change (screens `evidence/uat-2026-12-09/before-*`), fixed at the root, and walked again in the real apps (Windows through UI
Automation, Android emulator through CDP) on a second isolated database. **Status: FIXED and VERIFIED LIVE on this PC; physical
phone/tablet and venue-PC re-walk by the owner still PENDING.** Nothing here is marked closed on a unit test alone.

| ID | Root cause | Fix | Before â after (live) |
|---|---|---|---|
| UAT-06 (P0) Paid takeaway/delivery vanished from My Orders and Orders while the kitchen still had it | `ListActiveOrders` dropped every `Paid` order. Since BD-04b payment never closes kitchen tickets: a Paid order stays Paid until its last ticket is picked up / handed over / served, and only then `KitchenSync` closes it as Completed. So "Paid" meant "money in, food maybe not out", and those orders were invisible. Android's Completed tab made the mirror mistake (every Paid order counted as finished). | One server definition, `OperationalOrders` (SQL) = `OrderProgress.IsOperationallyActive` (Contracts): an order is Active until Completed/Cancelled, and a Paid order only while one of its kitchen tickets is still open (New, Preparing, or Ready and not handed over). `GET api/orders/active` uses it; `GET api/orders` gains `scope=Active/History` and `search` (order no., customer name/phone, table) with the same rule, paged, History newest-closed first, `mine=true` keeps My Orders' ownership. Both clients' Completed/History use the server scope. | 0.3.6: #1001 paid with its ticket New â Orders "0 active orders", My Orders "0 active orders", Kitchen Display still shows TA-1001 New (`before-04/05/06`). After: paid takeaway/delivery stays Active through New â Preparing â Ready, leaves Active only on handover, then appears in History (`after-05/07/09/14/17`). |
| UAT-07 (P1) A new takeaway showed "Bill requested" instead of "Sent to kitchen" | `OrderBuilderViewModel.BillOnSend => NewOrder && IsTakeaway`: every takeaway send also called `BillTakeawayAsync` â `RequestBill`, and jumped to Billing. | Default is **Send to kitchen** (full-width primary). **Bill & send** is a separate, explicit button for a new takeaway *or* delivery (advance payment); the Quick bill counter-sale screen still bills with its one button. The choice lasts for that send (and its automatic retry) only. Page subtitle reworded. | 0.3.6: builder offers only "Bill & send to kitchen"; the order lands as **Bill requested** (`before-01/03`). After: Save draft Â· Bill & send / **Send to kitchen** (`after-01`); the order shows **Sent to kitchen Â· Unpaid** (`after-02`); Bill & send generates the bill and opens the counter (`after-12/13`). |
| Found while fixing (scenario I) | A payment and the hand-over of the last ticket at the same moment could both miss the close: the payment saw a ticket still open, the kitchen saw the order still Billed â order stuck **Paid** forever with nothing in the kitchen. | Bill commands (after the bill lock) and kitchen-ticket / serve commands lock the order row (`SELECT â¦ FOR UPDATE`, table row first for a dine-in, the order the seating commands use). Whichever commits second sees the other and closes the order. | 0.3.6 server, 5 simultaneous pay+handover rounds: round 1 left #1002 **Paid** with its ticket Completed (`race-5104-old.txt`). After: 5/5 rounds Completed, 1 payment, 1 invoice each (`race-5105.txt`); Application test `PaymentAndLastHandover_AtTheSameMoment_CloseTheOrderOnce` fails with the lock disabled and passes with it. |

## Separate statuses (requirement 3)
`OrderSummaryDto` now carries, derived on the server from the authoritative tickets and bills in two grouped queries per page (no N+1):
`KitchenStatus` (least advanced open ticket: New â "Sent to kitchen", Preparing, Ready, Completed â "Served" dine-in / "Handed over"
packed), `TicketCount/OpenTicketCount/ReadyTicketCount`, `FulfillmentState` (Pending, AwaitingCollection â "Ready to serve" / "Awaiting
collection" / "Awaiting rider", HandedOver), `PaymentState` (Unpaid, BillRequested, PartiallyPaid, Paid, Refunded â from the bills'
settled state, paid amount and refund status), `BillTotal`, `PaidAmount`, `BalanceDue`, `ClosedAtUtc`. Nothing is stored; nothing is
inferred from the lifecycle `Status` alone. Labels/tones/icons come from the one `StatusPresentation` map both clients use. New fields are
additive (older clients ignore them; the phone card falls back to `Status` when a server sends none).

## Order workspace (requirement 4)
**Orders (Desktop):** Active | Completed / history chips; channel chips; search (order, table, customer, phone â server-side in History);
columns # Â· CHANNEL badge Â· TABLE / CUSTOMER Â· items Â· total (bill total once billed) Â· KITCHEN badge Â· PAYMENT badge Â· time (elapsed, or
close time in History); History paged 50 per page. Pane: channel, kitchen, payment and handover badges, balance still due, customer and
address, every KOT with its state ("Handed over" for packed orders), items, bill total; **Continue order** (permitted roles, not in
History), **Bill now / Open bill** only while money is owed, **Hand over** (kitchen.handover â cashier/manager; never Admin, whose kitchen
view stays read-only), **Receipt** (opens Closed Bills searched for that order on its day). **My Orders (Desktop):** same scopes,
channel chips and search over the user's own orders (`mine=true` in History); cards with channel/kitchen/payment badges, customer, "1 of 2
KOTs ready or out", total and "â¹68.00 due", Hand over / Bill / Receipt buttons. **Android My Orders:** Kitchen and Payment states on every
card, customer, bill total and amount due, the 4-step timeline driven by the kitchen state (a paid order still cooking used to draw all
steps done), Completed tab from the server's History scope. Live refresh: both Desktop lists reload through the coalescing
`RefreshCoordinator` on order, bill, payment and kitchen-ticket (created/updated/handed-over) events; a load requested mid-load runs once
more instead of being dropped.

Found during the walk and fixed: the Orders pane went blank after any live refresh (the grid pushed a null selection while the rows were
rebuilt â pre-existing, made visible by the extra kitchen events); History reloaded endlessly once opened (clearing the chip lists pushed a
null channel that triggered another History load â caught by UI Automation timing out, now pinned by a test that plays the ListBox's part);
"1 items Â· 1 guests"; clipped columns with the pane open; "Send to kitchen" clipped beside Bill & send.

## Live walk (2026-12-09)
Before: 0.3.6 binaries (`scratch-uat/api`, `scratch-uat/desktop`) on DB `hotelpos_uat_1209_before`, :5104. After: this branch on DB
`hotelpos_uat_1209_after`, :5105; WPF app via UI Automation (window captured with PrintWindow), Android 0.3.7-debug on the
`hotelpos_e2e` emulator via CDP. Kitchen, cashier and waiter steps that happen on other devices went through the API as those staff
(kitchen1, cashier1, waiter1) â the same calls their screens make â while the Desktop screen stayed open untouched, so each capture also
shows the live refresh (G).

| # | Scenario | Result (server read-back â screen) |
|---|---|---|
| A | Takeaway â Send to kitchen â Accept â Preparing â Ready â Payment â Handover | #1001 Submitted/New/Unpaid â Preparing â Ready (Awaiting collection) â Paid, still **Active** â handed over â Completed, gone from Active (`after-01..06`) |
| B | Takeaway â Send â **paid before preparation** â kitchen â handover | #1002 Paid with ticket New **stays Active** â Ready â handed over â Completed (`after-07/08`) |
| C | Delivery â Send â payment â kitchen â Ready â rider handover | #1005 (Meena R) Paid + New stays Active â Ready "Awaiting rider" â handed over â Completed; found in History by phone 9876500011 (`after-09..11, 20a`) |
| D | Takeaway â **Bill & send** â bill â payment | #1006: bill generated, counter opened; no shift â open shift â cash â¹168 â INV-202612-000004; order Paid, ticket still New, **Active** (`after-12..14`) |
| E | Partially paid, food handed over | #1003 handed over, â¹100 of â¹168 â **Active**, "Partially paid", "â¹68.00 due", Bill offered (`after-18, after-22`) |
| F | Two KOT batches, paid while one still cooks | #1007: 1007-1 Handed over, 1007-2 Preparing, Paid â¹504 â **Active**, Kitchen "Preparing", "1 of 2 KOTs ready or out" (`after-17, after-22`) |
| G | Lists update automatically after each transition | every AâF capture taken with the screen untouched after the API step; My Orders/Orders and the phone reloaded on their own |
| H | Reopen completed orders through History | Orders â Completed / history: 10 orders newest-closed first (`after-19`); #1005 pane: customer, address, KOT 1005-1 Handed over, bill â¹336 â **Receipt** â Closed Bills INV-202612-000003 (`after-20, after-21`); My Orders â Completed (`after-23`) |
| I | Simultaneous kitchen completion and payment | takeaway pay â¥ counter handover Ã5 â 5/5 one payment, one invoice, Completed (`race-5105.txt`); dine-in pay â¥ waiter pickup Ã4 â 4/4 one payment, Completed, table still Occupied, no deadlock (`race-dinein-5105.txt`); old server left 1 of 5 stuck Paid (`race-5104-old.txt`) |
| J | Dine-in PaidSeated and explicit departure | #1013 on T01 chairs 1â2: picked up + paid â order Completed, T01 **Occupied, "2/4 seated"** (payment released nothing) (`after-16`) â Mark departed â T01 Available |
| Android | Phone My Orders (waiter1), 0.3.7-debug on the emulator | #1015 Kitchen Ready Â· Payment Partially paid Â· â¹68.00 due; #1014 Kitchen Preparing Â· Payment Paid (still Active); #1017 delivery Sent to kitchen Â· Unpaid with customer; Completed tab: #1016 Handed over Â· Paid, #1013 dine-in (`android-*`) |

Kitchen-side transitions also refreshed the phone on its own: #1014 went Preparing â Ready while the phone sat on My Orders
(`android-03-live-update-1014-ready`). `android-before-timeline-fix-*` shows the card timeline drawing every step done for a paid order
still cooking (found on the phone, fixed: the steps follow the kitchen state).

Not walked live: the builder's Delivery tab could not be switched through UI Automation (RadioButton `Select()` was ignored), so the
scenario-C delivery was created through the API as admin; the delivery builder path itself was walked in the 2026-12-08 pass (UAT-03).
The walk ran on debug builds of this branch; the release builds below were made after the last code change and checked for the
corrected source.

## Regression
Domain 821 Â· Application 662 Â· Api 341 Â· Client 579 Â· Desktop 866 (+2 skipped) = **3,269 passed, 0 failed, 2 skipped** (each project
separately, after the last code change). New tests: Application `OperationalVisibilityTests` Ã8 (AâF, H, History ownership, Active
scope = active endpoint, the pay â¥ handover race â fails with the lock disabled); Desktop `OrderStatusRowTests` Ã6 and builder tests
(Send never bills; Bill & send bills, takeaway and delivery; dine-in has no Bill & send; History loads once while the chip lists push a
null selection); Client `OrderProgressTests` Ã12 (derivation rules, every new status mapped, phone card states, due, timeline).
Updated: the phone Completed-tab test now expects the server's History scope.

## Still open
Owner re-walk on physical phones/tablets and venue PCs Â· clean-machine install of 0.3.7 Â· items from earlier passes (Authenticode,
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
release certificate as 0.3.5/0.3.6 (SHA-256 899bebf7â¦a4fd13), so phones update in place. The installers have not been run on a clean
machine in this pass.

---

# Real-device UAT defect closure â 2026-12-08 (branch `fix/uat-defect-closure`, from `feature/busy-service-usability` â main 91412740)

Owner trial on Windows Desktop and Android found five operational defects that the automated suites missed. UAT-01, UAT-03 (Android)
and UAT-04 were reproduced as failing tests on the old code, built from the payloads the server really sends (the old Desktop test had
put a current order on a paid group, which the server never does). UAT-02 and UAT-05 were reproduced by reading the code paths (pencil â
`EditNote`; View â `RequestBillAsync` / `Tables` with a null id); their tests drive commands that did not exist before. All fixed at the root. **Status per defect: FIXED and VERIFIED LIVE on this PC (WPF app through UI
Automation, Android emulator through CDP) against an isolated database â physical phone/tablet re-walk by the owner still PENDING.**
None is marked closed on a unit test alone; the live walk is below.

| ID | Root cause | Source files changed | Before â after | Windows evidence | Android evidence |
|---|---|---|---|---|---|
| UAT-01 (P0) Desktop could not start a second customer group on a partly occupied table | `TableDetailsViewModel.ShowNewOrder` required `CurrentOrderId == null`; the server already accepts a new group that names free chairs (CreateOrder + ChairLifecycle lock/validate) | `Desktop/Modules/Tables/TableDetailsViewModel.cs`, `TableDetailsView.xaml`, `Desktop/Modules/Orders/OrderBuilderViewModel.cs` | Only the existing order offered â **Continue order** + **New order Â· N free chairs** (never on joined tables, whose party owns every chair; refused for viewers). Guests keyed and capped at the free chairs; the builder preselects free chairs and the guest count follows tapped chairs (Android parity). Always a new order (no order id) | `PartialTableAndPaidSeatedTests` UAT01 Ã3 (6 of 7 new tests failed on the old code) | Android already used ChairPicker â new order; unchanged |
| UAT-02 (P1) Pencil on a cart line only edited the note | Desktop pencil bound to `EditNote`; Android edit removed and re-added the line when extras changed (moved it, merged it into an identical line) | `CartItemViewModel.cs`, `ModifierPickerViewModel.cs`, `OrderBuilderViewModel.cs`, `OrderBuilderView.xaml`, `Client.Shared/Services/OrderComposer.cs`, `OrderBuilderPage.razor` | **Edit item** reopens the picker with portion, extras, quantity, note and parcel preselected; line-total preview; **Update item** writes into the same line (same object, same place, no merge); Cancel keeps it. Required choices, counted stock and sold-out checked. Separate cooking-note key. Sent lines still go through the amendment actions | `EditCartItemTests` Ã7 (Half Biryani â¹280 + Raita â¹20 = â¹300; Full Ã2 = â¹1,040; parcel â¹10 once) | `OrderComposer.Customize` + `CustomizeCartLineTests` Ã3 |
| UAT-03 (P1) Adding food to a sent delivery asked for the customer again (Android) | `ApplyOrderMetadata` restored the channel but not the customer; `ApplyDraft` then blanked it from an append draft; `SendAsync` validated delivery details for every send | `OrderBuilderPage.razor`, `WaiterApi.cs`, new `UpdateDeliveryDetails` command + `PUT api/orders/{id}/delivery-details`, `OrderContracts.cs`, `AuditActions.cs`; Desktop `OrderBuilderViewModel.cs`/`.xaml` | Customer comes from the order; required only to **create** a delivery (new or held); appends/supplementals never ask. Compact customer line + **Edit details** (waiter or manager, until billed, audited) | Desktop shows the same customer line in append mode; `UAT05_ContinuingASentDeliveryâ¦` | bUnit `DeliveryContinuationScreensTests` Ã3 (the add-food test failed on the old page); Application `Create_DeliveryOrderâ¦` (append keeps customer; edit/validation/ownership) |
| UAT-04 (P0) Table showed Available with chairs 1, 2, 4 PaidSeated; paid group could not be released | (a) A paid group is neither an active bill letter nor the table's current order, so Desktop never loaded it and **Mark departed** never appeared; a chair tap set the group but `TargetOrderId` ignored it unless the table had several active groups. (b) **Release table** (both clients) was offered on Occupied-with-no-current-order, which is exactly the PaidSeated state; `ReleaseTable` set the table Available and left the chairs PaidSeated with active links | `ReleaseTable.cs`, `TableDetailsViewModel.cs`, `TableDetailsView.xaml`, `TableDetailsPage.razor` | Paid groups listed from their chairs ("Bill A Â· chairs 1,2,4 Â· #1012 Â· paid, still seated"); the only group opens by default; chair tap opens any group; Mark departed follows the server capability (cashier included where granted). Server refuses Release while any group holds chairs and names the group; clients hide it and Occupy. Departure frees only that group's chairs (or Cleaning) | `PartialTableAndPaidSeatedTests` UAT04 Ã4 (incl. the owner's Available+PaidSeated state) | Release hidden while chairs are held; server `ReleasingATable_WhileAPaidGroupStillSitsâ¦` (failed on the old handler) |
| UAT-05 (P0) Desktop could not reopen/continue a sent takeaway or delivery | Dashboard View â `Tables` with a null `TableId`; Orders and My Orders View called `TablelessOrders.OpenAsync`, which **requested the bill** (looking at an order sent it to billing) and offered no Add items | new `OrderNavigation.cs` (+`OrderFocus`), `ActiveOrdersViewModel.cs`/`.xaml`, `OrderListViewModels.cs`, `OrderListView.xaml`, `DashboardViewModel.cs`, `OrderBuilderViewModel.cs`, `StatusLabels.cs`; Android builder title | One channel-aware path by OrderId: **View** (dine-in â its table; takeaway/delivery â Orders detail pane with customer and KOT history, or the builder for staff without the Orders screen), **Continue order** (same order, new KOT; supplemental once paid; held â resume), **Bill** only on its own button. Back/Send return to the same order. Titles "Delivery Â· Adding to order #N"; My Orders totals in â¹ | `OrderContinuationTests` Ã8, `ContinueDeliveryBuilderTests` | Title "Delivery Â· Order #N Â· Add items" |

## Cross-platform parity checked (code review, both clients against the same server rules)
New group on free chairs (server CreateOrder with chairs; both clients now offer it) Â· item edit in place (shared `OrderComposer` rule
mirrors `CartItemViewModel`) Â· delivery details required only on create Â· Release refused while chairs are held (server, both clients) Â·
Mark departed from the server capability (Desktop now uses it like Android) Â· supplemental after payment (unchanged builder path on both).
Not changed: joined-table party rules (MT2), cross-waiter combine, transfers.

## Live re-walk (2026-12-08, isolated DB `hotelpos_uat_1208`, API 0.3.6 on :5102)
"Before" = the pre-fix builds of 2026-12-07 (WPF app, Android 0.1.0 debug build); "after" = 0.3.6 from this branch, same server and data.
Setup (orders, the T02 payment, kitchen steps of #1005) went through the API as the named staff â the same calls the screens make; every
defect action was done in the real UI. Screens: `evidence/uat-2026-12-08/` (`before-*`, `after-*`); server read-back: `verify-desktop.txt`.

| # | Scenario | Before (screen) | After (screen â server record) |
|---|---|---|---|
| 1 | T01 Bill A C1/C2 â Bill B on C3 â another on C4 (Windows) | Only Add items / Merge / Combine / Cancel (`before-T01-details`) | **New order Â· 2 free chairs** + **Continue order**; builder greys C1/C2, preselects C3 â #1006 Bill B C3; then **New order Â· 1 free chair** â #1007 Bill C C4; button gone at 4/4 (`after-T01-*`) |
| 2 | Edit unsent Half Biryani, add Raita, change portion and quantity (Windows) | Pencil only (`before-builder-pencil`) | **Edit item** â Half â¹280 + Raita = **Line total â¹300.00**; Full Ã2 â â¹1,040; Update item â one line "Mutton Biryani (Full) Â· Raita" â server #1006: 2Ã Full + Raita = 1,040.00 (`after-edit-item-*`) |
| 3 | Android: delivery sent, reopen, add food | Sheet "Customer name, phone, and delivery address are required." with empty fields (`before-android-delivery-after-send`) | "Delivery Â· Order #1005 Â· Add items", customer line + Edit details, no sheet â KOT 1005-2 on #1005 (`after-android-*`) |
| 4 | Paid group still seated on T02, mark departed (Windows) | No Mark departed; chair tap opens nothing; Release offered â the 0.3.6 server now refuses it: "Bill A (#1002) on chairs 1,2,4 has paid and is still seated. Mark the group departedâ¦" (`before-T02-*`) | "Bill A Â· chairs 1,2,4 Â· #1002 Â· paid, still seated" + **Mark departed** (no Release) â T02 Available, C1âC4 Free, #1002 Completed, audit `Order.GroupDeparted` (`after-T02-*`) |
| 5 | Takeaway sent, reopen, add items (Windows) | Orders **View** requested the bill (#1003 â BillRequested, bill created) and jumped to Billing (`before-orders-view-takeaway`) | View shows the order only; Continue order â server's "withdraw the bill request first" â withdraw with reason â KOT 1003-2 on #1003, audit `Order.BillWithdrawn` |
| 6 | Delivery sent, reopen, add items (Windows) | â | "Delivery Â· Adding to order #1004" + customer â KOT 1004-2, customer kept |
| 7 | Dashboard View per channel | Takeaway View â plain Tables, no order (`before-dashboard-view-takeaway`) | Delivery View â Orders screen on #1004 with customer, KOT history, Continue order, Bill now (`after-dashboard-view-delivery`) |
| 8 | Android â Windows â kitchen â counter | â | #1005 continued on Android (1005-2) and Windows (1005-3); kitchen served all three; Windows counter: no-shift guard asked to open a shift, then cash â¹305.00, invoice INV-202612-000002, order Completed |
| 9 | Joined 4+6 tables, ten guests | â | `busy-day-0.3.6.txt` L1/L2: joined, one order, 10 chairs |
| 10 | Duplicate send, payment protection, stock, parcel once per line | â | `busy-day-0.3.6.txt`: double tap â one order/KOT; two cashiers â one payment; lost-response retry â one payment; last-3-Vada race one winner, sold-out refused, refill; parcel once per line; 67 bills reconcile â **77 PASS / 0 FAIL** |

Found during the walk and fixed: menu categories and chairs were announced to screen readers as code ("MenuCategoryDto { â¦ }", a class name);
the picker price had no â¹; Back read "Tables" while continuing a delivery; Android offered a Dine-in/Parcel toggle when adding to a delivery.

## Regression
Domain 821 Â· Application 654 Â· Api 341 Â· Client 567 Â· Desktop 856 (+2 skipped) = **3,239 passed, 0 failed** (each project separately;
Desktop and Client re-run after the walk fixes). Two tests caught real gaps on the way: the authorization matrix (new route) and an
older-server order with no channel (now treated as dine-in when it has a table).

## GitHub Actions
The red run on 91412740 is **Dependabot** ("nuget in /Restaurant_Pos - Update", step *Run Dependabot*), not the application: CI on the same
commit passed, and the two github-actions Dependabot updates on 2bc35d69 passed. The public annotation only says "The updater encountered
one or more errors"; the log needs repository write access (network/updates/1767237468). Probable cause, **not confirmed**: the NuGet
updater restores every project under /Restaurant_Pos including `HotelPOS.Android` (`net10.0-android`), which needs the maui-android
workload (the same NETSDK1147 seen locally). Owner action: open that update log; if confirmed, exclude `src/HotelPOS.Android` from the
nuget update (Dependabot `exclude-paths`) â no application change needed.

## Still open
Owner re-walk on physical phones/tablets and the venue PCs Â· install test of the 0.3.6 installers on a clean machine Â· Dependabot log
(owner access) Â· items from the earlier passes (Authenticode, thermal printer, cash drawer, GST policy).

## Release 0.3.6 (`C:\a-personal\release-0.3.6`, built from 8bde6011)
| File | SHA-256 |
|---|---|
| HotelPOS-Server-Setup-0.3.6.exe (API, PostgreSQL 18.6, client update + signed latest.json) | 7799a679ee803919cd67e9d1a17437a0ac253c7633553e3c4055e7410b8dfa3a |
| HotelPOS-Client-Setup-0.3.6.exe | 2f784dd45cbe58480d838f9ec274ed769e7327b4469575dcfd3fe81b3fafaa12 |
| android/HotelPOS-Staff-0.3.6-release.apk (com.hotelpos.staff 0.3.6 / 306) | 8283d5d5095d8b27e13594fa7b336786475c1bff37ab1d3b5ae71498d2167d75 |

Source check: published assemblies report 0.3.6 and contain strings that exist only in the fixed code ("paid, still seated", "free
chair", "has paid and is still seated", the delivery-details route). APK signed with the same release certificate as 0.3.5
(SHA-256 899bebf7â¦a4fd13), so phones update in place. The live walk ran on c47da4f6; the five small walk fixes in 8bde6011 are covered by
the re-run Desktop/Client suites, not re-walked. The installers have not been run on a clean machine in this pass.

---

# Busy-service pass â 2026-12-07 (branch `feature/busy-service-usability`, from main 91412740)

Isolated demo server (fresh DB `hotelpos_busyday_1207`, :5100) with 28 tables (2/4/5/6/8 seats), 206 dishes, 3â4 stations, 6 waiters,
2 tills. Full-day API simulation `tools/scenarios/busy-day.ps1` (fresh DBs, 223 items): **82 PASS / 0 FAIL**, 67 bills
(`evidence/busy-day-2026-12-07.txt`). Live: release-build code on the Android emulator (WebView driven over CDP, timed per tap) and the
WPF app through UI Automation (`--profile busyday`).

## Defects found and fixed
| # | Defect (how found) | Fix / evidence |
|---|---|---|
| 13 | Counter combine of two bills whose food was already **Served** failed ("Order N is Served and cannot be cancelled") â simulation | `Order.CloseAsConsolidatedSource` (kitchen band, no lines left); `Combine_WhenBothFamiliesHaveAlreadyBeenServed_â¦` |
| 14 | Day End closed while **paid guests never marked Departed** still held chairs (18 chairs in the run) â seated next morning â simulation | Overridable `SEATED_GUESTS` check; desktop opens Tables; `Precheck_ListsPaidGuestsStillSeated_â¦` |
| 15 | Cashier toast "**Paid. Table T01 is free.**" while the server kept chairs PaidSeated (BD-01); takeaway got "Table  is free." â live desktop | Message names the guests and Departed; `SettlingABill_NeverSaysTheTableIsFree_â¦` |
| 16 | Waiter Home drew the **whole floor twice** (card grid â2Â½ screens at 28 tables) above My tables / Ready to pick up; pulled the full table map every refresh â live APK | Ready + Bill requested first, then My tables; compact free-table list; one all-clear line; no table-map call; `Home_PutsReadyFoodAndBillsFirst_â¦` |
| 17 | "**Two more Dosas**" meant searching 206 dishes again; every plain dish went through the options sheet â live APK | "On this order" chip (default in Continue order); first tap on a plain dish adds it (a second tap still opens the sheet for a differently-instructed line); `AppendMode_OpensOnThisOrdersDishes_â¦` |
| 18 | Bill queue rows / payment methods / KPI tiles announced to screen readers as class or record dumps â UI Automation | Readable `ToString()`; `ListRows_HaveReadableAutomationNames` |

## Task measurements (emulator, release code, think time excluded)
| Task | Before (0.3.5) | After | |
|---|---|---|---|
| T05 asks for 2 more Masala Dosa â add-on KOT accepted | 7 taps + 11 typed chars, 1.30 s app time | **5 taps, 0 typed**, 0.52 s warm | add-on POST 448 â 148 ms |
| Waiter Home â see Ready food + Confirm pickup | below 22â28 table cards (scroll â2Â½ screens) | first section under Quick actions, no scroll | |

Desktop (UI Automation polling included, so conservative): login â shell 751 ms; warm module switch Cashier home â¤129, Closed Bills â¤120,
Takeaway â¤183, Billing â¤217, Tables â¤256 ms; cash payment â¹882 with â¹1,000 tendered â change â¹118, invoice issued, queue 7 â 6.
Start-up: window shown 410 ms, start-up flow 579 ms (PERF trace).

## Simulation latency (localhost, p50 / p95 ms; owner target)
Table refresh 189/242 (500) Â· submit 59/107 (750) Â· 6 simultaneous submits 104/257 (750) Â· add-on 51/76 (750) Â· payment 48/76 (1000) Â·
reports 50/96 (2000) Â· kitchen actions 35/â50 (500).

## Reconciliation (simulation, final run)
67 bills, 0 arithmetic problems (lines, parcel, discount, GST, round-off, paid = total). Payments report = both X-reports = Day End:
Cash â¹27,088 (â¹50 refunded), Card â¹14,279, UPI â¹14,454. Till 1 expected = float 2,000 + cash 12,122 â refund 50 = â¹14,072, counted
14,072 (0 variance); till 2 = 1,500 + 14,966 = â¹16,466 (0 variance) â UPI/card never in the drawer. Day End gross â¹55,821, discounts 112,
tax 3,396.75, refunds 50, net â¹55,771. Parcel 4 Ã 40 + 5 = â¹165, once per line. Concurrency: last-3-Vada race, two cashiers on one bill,
lost payment response retry, double-tap Send â one winner / one payment / one order each.

## Regression (one full run after the changes)
Domain 821 Â· Application 653 Â· Api 341 Â· Client 561 Â· Desktop 833 (+2 skipped) = **3,209 passed, 0 failed** (each test project run
separately; `dotnet test HotelPOS.sln` stops at NETSDK1147 because the Android project needs SDK 10.0.300).

## Still open (not engineering)
Release build of these changes (version bump, installers, APK) not made in this pass Â· release-signed APK needs the owner's keystore Â·
Authenticode certificate Â· physical phone/tablet, thermal printer, cash drawer, restaurant Wi-Fi Â· GST policy items (accountant) Â·
rotate leaked dev DB passwords / branch protection (owner).

---

# Final acceptance â 0.3.5 (2026-12-06)

Branch `feature/final-acceptance` (from main 6642a99 = 0.3.4). Evidence: `evidence/` (screens, perf, scenarios-0.3.5.txt).
Status keys: VERIFIED Â· FAILED â FIX REQUIRED Â· BLOCKED â EXTERNAL DEPENDENCY Â· OWNER APPROVAL REQUIRED.

## Defects found and fixed in this closure
| # | Defect (how found) | Fix / evidence |
|---|---|---|
| 1 | Combine into an order still in the kitchen crashed (EF "association severed") â race test | Order.AbsorbItemKeepingBatch sets OrderId; `CrossWaiterCombineTests` |
| 2 | After cross-waiter combine, Ready notice named T01/waiter1 for T02 food | KitchenSync ReadyOrigin uses the ticket's table/waiter |
| 3 | Original waiter could not confirm pickup of their moved food | PickupPolicy accepts the source order's waiter (WaiterPickup); others still Forbidden |
| 4 | Departed freed T02 chairs but left T02 Occupied | ChairLifecycle re-checks every table whose chairs it frees |
| 5 | Second table vanished from both waiters' My Tables | GetMyTables shows an order on every table where it holds chairs |
| 6 | Cashier at 1366x768 @125% (1093x614 DIP): bill lines scrolled away | Adaptive workspace (queue drawer, pinned header/totals/actions); render test at 1093x614/1024x600/1180x640 |
| 7 | Waiter builder kept the full chair picker above the menu | Compact customer-context line + "Chairs" expander; bUnit tests; live APK screenshot |
| 8 | Waiter screens showed money without â¹ | Shared Rupees formatter on waiter screens |
| 9 | Picker highlighted the next free letter instead of the order's own bill | ChairPicker marks the order's bill |
| 10 | My orders â lettered group opened the table overview (extra tap); timeline labels ran together (live APK) | orders/{id} for lettered groups; timeline width/spacing |
| 11 | E2E test reused one DB that aged past the 7-day trial | per-run DB, dropped after; test passes |
| 12 | Perf tracker quoted p99 as p95 (table map, payment) | corrected; tool now prints owner targets next to the strict 300 ms budget |

## Requirement status
| Area | Requirement | Status | Evidence |
|---|---|---|---|
| Workflow | Independent groups on one table, separate chairs/bills, occupied chair refused | VERIFIED | scenarios-0.3.5.txt A0âA4, A12âA13; ChairScenarioTests |
| Workflow | Joined 4+6 tables, 10 guests, one order/bill, add from either table, release | VERIFIED | B1âB8; MergedTableScenarioTests |
| Workflow | Same-customer additional order = new KOT with only new lines | VERIFIED | A5; live APK (+ADD B2) |
| Workflow | Accept â Preparing; Ready; pickup / kitchen Served; no double completion | VERIFIED | A6âA8; live APK accept |
| Workflow | Cross-waiter combine: ownership, tickets, pickup, serving table, chairs, My Tables, bill, payment, departure | VERIFIED (after fixes 1â5) | D1âD9; CrossWaiterCombineTests (6) |
| Workflow | Drafts survive offline + app kill; Continue order on Draft | VERIFIED | live emulator drill (0.3.3) |
| Workflow | Held orders, transfers, reservations/waitlist, refunds, cancellations | VERIFIED (automated) | Application/Api suites; not re-walked live |
| Finance | Parcel 4Ã40+5 = 165 before GST, once per line | VERIFIED | C1âC2 live; ParcelChargePerLineTests |
| Finance | Mixed UPI+cash exact; UPI excluded from drawer; X-report | VERIFIED | A10, C3; live-flow 13-cashier-x-report |
| Finance | Combine shows every affected bill; refuses unselected split parts; 2â6 limit | VERIFIED | PaymentFlowTests; Desktop combine tests |
| Finance | Concurrent payments / duplicate retries / lost response | VERIFIED | TwoPaymentsAtOnce stress; drills; restart drill |
| Finance | Combined bill rounding: one round-off instead of two (â¹1 difference possible) | VERIFIED + DOCUMENTED | CrossWaiterCombineTests |
| Finance | GST policy items (closed-period refunds etc.) | OWNER APPROVAL REQUIRED | accountant |
| UI | Cashier vs reference (cards, payment panel, method tiles, â¹) | VERIFIED | fa-cashier-*.png; live-flow-0.3.5 |
| UI | Cashier small laptop 1093x614 DIP | VERIFIED | fa-cashier-1093x614-*.png; FaDesk render test |
| UI | Waiter compact context, menu first, â¹, sticky cart | VERIFIED (emulator) | live-0.3.5-android-*.png |
| UI | Kitchen board three columns, one primary action, phone pills | VERIFIED (emulator) | live-android-kitchen-phone-after-fix.png |
| UI | Admin/Manager dashboard (â¹, one status colour map, ops strip) | VERIFIED (render + live) | px-desktop-*, live-admin-* |
| Perf | Owner p95 targets at realistic concurrency (10 clients, 3 s think, 3 min, 547 cycles) | VERIFIED â strict 300 ms PASS + OWNER TARGETS PASS, 0 errors, 567/567 events | final-load-10c.*: submit 58, table 23, payment 39, kitchen 22 ms p95; reports cold â¤ 64 ms (xlsx 64 ms) |
| Perf | Sustained 15 min (2,636 cycles â 5 busy days of orders) | VERIFIED â PASS both, 0 errors, 2,656/2,656 events | final-soak-15m.*: submit 99, table 70, payment 74 ms p95. WATCH: overall p95 47 â 94 ms as data grows (still âª targets) |
| Perf | Client-side interaction latency on a real phone / restaurant Wi-Fi | BLOCKED â EXTERNAL DEPENDENCY | emulator + localhost only; desktop cold start to window 4.0 s, warm login 0.1 s |
| Reliability | Server restart, Wi-Fi drop, app kill, duplicate taps, SignalR reconnect (E2E) | VERIFIED | drills; ConnectionResilience E2E |
| Security | Device credential races, rate limiter, ownership rules | VERIFIED | DeviceCredentialConcurrencyTests; observed 429 |
| Security | Rotate leaked dev passwords, branch protection, required checks | OWNER APPROVAL REQUIRED | GitHub settings |
| Packaging | Server/Client installers 0.3.5 (commit 520452f5), clean install, 0.3.4â0.3.5 upgrade | VERIFIED (Windows Sandbox, idle machine) | release-0.3.5\sandbox-final2\out; SHA256SUMS.txt. A run started while the PC was compiling timed out for 0.3.4 too (environmental), re-run passed |
| Packaging | Release-signed APK | BLOCKED â EXTERNAL DEPENDENCY | owner keystore password |
| Packaging | Authenticode signing of installers | BLOCKED â EXTERNAL DEPENDENCY | code-signing certificate |
| Hardware | Physical phone/tablet, thermal printer, cash drawer, restaurant Wi-Fi | BLOCKED â EXTERNAL DEPENDENCY | owner session (checklist in report) |
