# 17 User Acceptance Test (UAT) Checklist

> **READ THIS FIRST**
> - **Nothing in this checklist has been executed.** Every Pass/Fail/Notes cell is blank on purpose.
> - **Automated tests do not replace this checklist.** They ran on one PC, in one process, with no real phone, tablet, touch screen, Wi-Fi drop or printer.
> - **Items marked REQUIRES PHYSICAL PRINTER (or needing any other hardware) are unverified** until someone does them on the real device.
> - Do not mark Pass from memory or from the documents. Mark Pass only after you saw the expected result with your own eyes.

**For:** the restaurant owner and a floor manager. **Use real devices on the restaurant Wi-Fi, with test data only** (test dishes, test tables, small amounts).

**How to fill in:** write **P** (pass), **F** (fail) or **N/A** in the Result column. For every F, write in Notes what you did and what you saw (device, screen, time). Take a photo if you can. Stop and tell the technician on any F in sections D or F.

**Before you start, know these two owner decisions (not bugs):**
1. Every portion sold takes **1** off the dish's stock count, whatever its size (500 g or 1 kg). There is no per-gram stock.
2. If the kitchen switches stock counting **off** for a sold-out dish, the dish stays sold out until the kitchen turns **Available** back on.

**Test people:** O = owner, M = floor manager, W = waiter, K = kitchen staff, C = cashier. **Devices:** SRV = server PC, WIN = Windows terminal, PH = Android phone, TAB = Android tablet.

---

## A. Setup

| # | Do this | Expected result | Result | Notes |
|---|---|---|---|---|
| A1 | SRV: open the HotelPOS API address `/health` in a browser | Shows Healthy | | |
| A2 | SRV: Services list, find **HotelPOS API** | Running, startup type Automatic | | |
| A3 | SRV: check Windows date, time and time zone | Correct for the restaurant | | |
| A4 | SRV: Administration, Licence | Shows Licensed, enough terminals, valid-until date is in the future | | |
| A5 | SRV: Administration, Devices | Every device you will use is listed with a clear name; unused ones are deactivated | | |
| A6 | SRV: confirm test staff exist: one waiter, one kitchen, one cashier, one manager, one admin | Each can sign in with their own password; no demo names such as `waiter1` | | |
| A7 | SRV: confirm a few test dishes (one with 2+ portions, one with stock count, one without) and 4+ test tables with 4+ chairs | All visible in the menu and table list | | |
| A8 | WIN (each terminal): open HotelPOS, enter server address if asked | App opens; sign-in screen appears | | |
| A9 | WIN: sign in as cashier | Opens; connection indicator shows green (connected) | | |
| A10 | WIN: look at the connection indicator for 1 minute | Stays green; no flicker to red | | |
| A11 | PH: install `HotelPOS-Staff.apk` (allow install from this source when asked) | App installs and opens | | |
| A12 | PH: first screen, enter server address, tap **Test connection** | Says "Connected to (restaurant name)" | | |
| A13 | PH: tap **Save**, sign in as waiter, choose **Waiter** | Home screen opens; connection pill shows **Connected** | | |
| A14 | PH: when asked, allow notifications and battery optimisation | Both allowed; phone shows "listening for orders" in the notification area | | |
| A15 | SRV or WIN: Administration, Devices | The phone appears as `APP-WAITER-xxxxxx`; rename it clearly | | |
| A16 | TAB: install the APK, enter the server address, Test connection, Save | "Connected to (restaurant name)" | | |
| A17 | TAB: sign in as kitchen, choose **Kitchen**, pick the station on the Station tab | Kitchen board opens; pill shows **Connected** | | |
| A18 | SRV: Devices | Tablet appears as `APP-KITCHEN-xxxxxx`; rename it | | |
| A19 | PH: close the app fully, open it again | Still signed in; no password asked | | |
| A20 | PH: wrong server address (e.g. one digit changed), Test connection | Clear error ("No HotelPOS server answered"); nothing saved | | |
| A21 | PH: sign out, then check the notification area | "Listening" notice is gone; no alerts while signed out | | |

---

## B. Waiter on Android (use the phone, then repeat key steps on the tablet)

| # | Do this | Expected result | Result | Notes |
|---|---|---|---|---|
| B1 | PH: sign in as waiter with a wrong password | Refused with a clear message; not signed in | | |
| B2 | PH: sign in with the right password | Home / Tables screen opens | | |
| B3 | PH: open **Tables** | All floor tables show with the right names and sections; free vs busy is clear | | |
| B4 | PH: tap a free table | Table details open | | |
| B5 | PH: choose 2 chairs (e.g. 1 and 2) for a new party | Those chairs are marked; party is created | | |
| B6 | PH: open the order builder for that party | Menu opens with dishes and prices | | |
| B7 | PH: add a dish with several portions; pick a **Half** (or smaller) portion | Line shows the portion name and that portion's price | | |
| B8 | PH: add the same dish in a **Full** portion | A separate line with its own price | | |
| B9 | PH: add a dish with a note or modifier | Note/modifier appears on the line and changes the price if it has a charge | | |
| B10 | PH: mark one dish as **Parcel** | Packing charge is added once per unit and shown | | |
| B11 | PH: change a quantity and remove one line before sending | Total updates correctly | | |
| B12 | PH: leave the screen without sending, then come back | Draft is still there | | |
| B13 | PH: tap **Send to kitchen** | Order is accepted; confirmation shown | | |
| B14 | TAB (kitchen): look at the board | The new ticket appears with the right table, chairs and dishes within a few seconds | | |
| B15 | PH: on the same table, **continue the order** and add one more dish; send | Only the new dish goes to the kitchen as a new ticket; the old ticket is not duplicated | | |
| B16 | PH: open table details | Shows kitchen status per ticket (new / preparing / ready) | | |
| B17 | TAB: kitchen marks the ticket **Preparing** | PH status changes to Preparing within a few seconds | | |
| B18 | TAB: kitchen marks the ticket **Ready** | PH shows a notification and the ticket as Ready | | |
| B19 | PH: with the app in the background (other app in front), repeat B18 on a second ticket | Phone alert arrives with sound; tapping it opens the right page | | |
| B20 | PH: tap **Confirm pickup / Served** for the ready ticket | Status becomes Picked/Served; kitchen board updates | | |
| B21 | PH: **Request bill** for the table | Request accepted; cashier sees the bill request on WIN | | |
| B22 | PH: try to choose a chair already used by another party at the same table | Refused with a clear message; no overlap allowed | | |
| B23 | PH: start a second party on other chairs at the same table | Works; each party keeps its own order | | |
| B24 | PH: open **My orders** | Shows only this waiter's orders | | |
| B25 | PH: sign in as a second waiter on the tablet; try to request the bill of the first waiter's order | Refused (unless the owner has allowed any waiter to edit) | | |
| B26 | PH: add a dish whose stock is 0 | Cannot be added; dish shows sold out | | |
| B27 | PH: order more than the remaining stock of a counted dish | Refused with a message saying how many are left | | |
| B28 | PH and TAB: both order the **last** portion of a dish at the same moment | One succeeds, the other is told it is gone; stock never goes below 0 | | |
| B29 | PH: cancel one sent line (with the permitted reason) | Only that line is cancelled; kitchen sees it; its stock returns | | |

---

## C. Kitchen

| # | Do this | Expected result | Result | Notes |
|---|---|---|---|---|
| C1 | TAB: board shows columns/status for **New**, **Preparing**, **Ready**, **Picked** | All four are present and understandable | | |
| C2 | TAB: new ticket arrives from PH | Shows table, bill/party letter, chairs, dishes, quantities, notes, portion names | | |
| C3 | TAB: parcel dish ticket | Clearly marked Parcel | | |
| C4 | TAB: move ticket New to Preparing | Moves; timer starts or continues | | |
| C5 | TAB: move ticket Preparing to Ready | Moves; waiter alerted (see B18) | | |
| C6 | TAB: move ticket Ready to Picked (after waiter pickup) | Moves out of Ready | | |
| C7 | TAB: put the tablet at normal kitchen position; stand **2 metres** away | Ticket timer numbers can be read without leaning in | | |
| C8 | TAB: same 2-metre test with a ticket that is late (timer running long) | Late state is obvious (colour and size), not only colour | | |
| C9 | TAB: kitchen screen in bright kitchen light | Text still readable | | |
| C10 | WIN (kitchen PC, if you have one): open Kitchen Display | Same tickets as the tablet; timers readable from 2 metres | | |
| C11 | TAB: open a ticket's detail | Items, notes, times and table info are complete | | |
| C12 | TAB: mark a counted dish **sold out** | Dish is unavailable on PH, WIN order screens within a few seconds | | |
| C13 | PH: try to add that sold-out dish | Not possible | | |
| C14 | TAB: **refill** the dish (set a new count, e.g. 5) | Dish is available again on PH and WIN; count shows 5 | | |
| C15 | TAB: see the dish's remaining count | Count visible on the kitchen screen | | |
| C16 | PH: see the same dish's count in the order builder | Same count as the kitchen shows | | |
| C17 | WIN (cashier or manager): see the same dish's count | Same count | | |
| C18 | PH: send an order with 2 of that dish | Count drops by 2 on **all** devices (PH, TAB, WIN) without refreshing | | |
| C19 | PH: add the dish to a draft but do **not** send | Count does not change on any device | | |
| C20 | PH: cancel the sent line | Count goes back up on all devices | | |
| C21 | TAB: a dish without stock counting | No count shown; never goes sold out by itself | | |
| C22 | TAB: kitchen on a different station sees only its own station's tickets | Tickets for other stations are not shown | | |
| C23 | WIN or PH: sign in as a **waiter** and try to open another station's kitchen board | Not allowed | | |

---

## D. Cashier on Windows

| # | Do this | Expected result | Result | Notes |
|---|---|---|---|---|
| D1 | WIN: sign in as cashier; open **Billing** | Queue, bill and payment panes all visible | | |
| D2 | WIN: select the table whose bill was requested in B21 | Bill opens with the correct lines, portions, packing, tax | | |
| D3 | WIN: open the **pre-payment statement** (provisional bill) | Shows lines, subtotal, tax, total; clearly not a final invoice | | |
| D4 | WIN: check one line by hand: quantity x price (+ packing) | Matches the screen | | |
| D5 | WIN: check tax and total by hand with a calculator | Matches within the rounding shown | | |
| D6 | WIN: apply a discount that needs approval | Asks for manager approval; applies only after approval | | |
| D7 | WIN: pay in **cash**, hand over more than the total | Shows correct change; bill settles | | |
| D8 | WIN: **final invoice** appears | Invoice number follows the prefix; total matches the statement | | |
| D9 | WIN: table after payment | Table is free (if no other party remains) | | |
| D10 | WIN: new test order; pay by **UPI** (exact amount) | Settles; payment type recorded as UPI | | |
| D11 | WIN: new test order; pay by **card** (exact amount) | Settles; payment type recorded as Card | | |
| D12 | WIN: try to pay card or UPI **more** than the balance | Refused | | |
| D13 | WIN: new test order; **mixed** payment (part cash, part UPI, part card) | Parts add up exactly to the total; bill settles once | | |
| D14 | WIN: pay only part of a bill | Bill stays open with the correct balance | | |
| D15 | WIN: order with 2 parties on different chairs; **split bill by chair** | Each party gets its own bill and invoice | | |
| D16 | WIN: add up the split invoices | Equals the original total exactly | | |
| D17 | WIN: pay one party only | Only that party's chairs are released; other party's order stays open | | |
| D18 | WIN: pay the last party | Table is freed only now | | |
| D19 | WIN: split the bill equally between 3 people | Shares add up to the exact total (no lost paisa) | | |
| D20 | WIN: refund part of a paid bill (manager approval) | Refund recorded; cannot exceed what was paid | | |
| D21 | WIN: refund the whole bill | Bill and payments show Refunded | | |
| D22 | WIN: void or refund with a reason; check stock choice (restock vs waste) | Stock changes as chosen; reason is recorded | | |
| D23 | WIN: reprint an invoice | Marked as a copy or reprint; number unchanged | | |
| D24 | WIN: **close the shift** | Asks for counted cash; shows expected vs counted and the difference | | |
| D25 | WIN: check the shift totals against your test payments | Cash, UPI, Card totals match what you took | | |
| D26 | WIN: **day end** | Completes; summary matches the day's bills | | |
| D27 | WIN: after day end, try to add a payment to a bill of the closed day | Refused with a message like "Business day … is closed. A manager can reopen it from Day End"; the manager can reopen it | | |

---

## E. Manager / Admin

| # | Do this | Expected result | Result | Notes |
|---|---|---|---|---|
| E1 | WIN: sign in as manager; open the **dashboard** | Sales, open orders, tables, kitchen counts load | | |
| E2 | WIN: dashboard numbers vs the test bills you made | Sales total matches the paid bills | | |
| E3 | WIN: sign in as **admin** on an Admin-type terminal and open the **kitchen monitor** | Shows live tickets (a manager can operate the kitchen, so the read-only monitor is the Admin view) | | |
| E4 | WIN: as that admin, try to change a ticket status in the kitchen monitor | No action buttons / not changeable (read-only) | | |
| E5 | WIN: Order Overview | Lists open orders; **Open** and expand buttons are reachable | | |
| E6 | WIN: open a table's order from Order Overview | Opens the right order | | |
| E7 | WIN: **approve** a pending discount request from the cashier | Approval releases the discount; recorded with your name | | |
| E8 | WIN: **reject** a discount request | Discount not applied; cashier told | | |
| E9 | WIN: Reports, sales for today | Total, GST, discounts, payment types listed | | |
| E10 | WIN: add up today's invoices by hand | Report total equals the invoices | | |
| E11 | WIN: report by payment type | Cash, UPI, Card match the shift close | | |
| E12 | WIN: report by dish | Quantities match what was ordered and not cancelled | | |
| E13 | WIN: refunds appear in the report | Refund shown and deducted | | |
| E14 | WIN: Administration, Roles and Permissions | Waiter cannot void, refund or discount; cashier limits are as the owner wants | | |
| E15 | WIN: Administration, Devices; deactivate the test phone | Phone is signed out / refused with "deactivated by an administrator" | | |
| E16 | WIN: re-activate the phone | Phone can sign in again | | |
| E17 | WIN: Administration, **Backup now** | Backup succeeds; a file exists in the backup folder | | |
| E18 | SRV: check the backup folder and its date and size | New file, sensible size | | |
| E19 | SRV (technician present): **restore** that backup into the **test** database | Restore completes; counts of bills and orders match | | |
| E20 | WIN: confirm the live data was not changed by the test restore | Today's bills are still there | | |
| E21 | SRV: scheduled backup time (default 03:30) is set and enabled | Shows enabled | | |
| E22 | O: agree who copies backups off-site, to what, and which day | Written down on this sheet | | |

---

## F. Connection loss (do this section with a technician)

Use real test orders. Do **not** do this during real service.

| # | Do this | Expected result | Result | Notes |
|---|---|---|---|---|
| F1 | PH: start a new order, add 3 dishes, do **not** send | Draft shows 3 dishes | | |
| F2 | Switch the **server Wi-Fi off** (router or SRV network). Start the 2-minute timer | PH pill changes from Connected to Reconnecting, then Offline | | |
| F3 | WIN: look at the connection indicator during the outage | Turns red (offline) | | |
| F4 | TAB: look at the kitchen board during the outage | Shows offline status; does not pretend to be live | | |
| F5 | PH: with Wi-Fi off, add one more dish to the draft | Draft keeps all 4 dishes | | |
| F6 | PH: with Wi-Fi off, tap **Send to kitchen** | Clearly says it is offline / not sent; **does not show "accepted"** | | |
| F7 | PH: check My orders / table details | The order is not shown as sent to the kitchen | | |
| F8 | TAB: check the kitchen board | No ticket for the unsent order | | |
| F9 | PH: close the app and open it again during the outage | Draft still there; app shows offline | | |
| F10 | After 2 minutes, switch Wi-Fi **back on** | PH, TAB and WIN show Connected / green within about a minute | | |
| F11 | PH, TAB, WIN: after reconnect, do **not** press refresh | Screens refresh themselves (tables, tickets, stock counts are current) | | |
| F12 | During the outage, change something from WIN **before** switching Wi-Fi off (e.g. mark a dish sold out) and check PH after reconnect | PH shows the new state | | |
| F13 | PH: after reconnect, send the draft | Order accepted **exactly once**; one ticket on the kitchen board | | |
| F14 | PH: send the draft, then immediately switch Wi-Fi off and on, then tap send again | Still only one order and one ticket | | |
| F15 | PH: switch on **airplane mode**, send, switch airplane mode off | Order appears **exactly once** after reconnecting | | |
| F16 | WIN: start a card payment; switch the network off just as you tap **Pay** | Screen says the result is unknown or offline; does not claim success | | |
| F17 | WIN: after reconnect, tap **Pay** again (retry) for the same bill | Bill is charged **once** only; one payment, one invoice | | |
| F18 | WIN: open the bill's payment list after F17 | Exactly the intended payments; no duplicate | | |
| F19 | WIN: during a short outage, try to open Billing | Clear offline message; no blank or frozen screen | | |
| F20 | SRV: restart the server PC during an open order | Service starts by itself; terminals reconnect; open orders intact | | |
| F21 | PH: notification arrives after reconnect for something missed | Missed items are visible on screen (nothing silently lost) | | |
| F22 | PH: user on poor Wi-Fi (walk to the far end of the floor) | App shows Reconnecting, then recovers; no crash | | |

---

## G. Screen sizes and themes

Check at each size: no button, total or action is cut off or unreachable; text is readable; nothing needs sideways scrolling.

| # | Do this | Expected result | Result | Notes |
|---|---|---|---|---|
| G1 | WIN **1024x768** touch terminal: sign in and open the Dashboard | Everything visible, nothing cut off | | |
| G2 | WIN 1024x768: **Billing** screen | Queue, bill and **Payment pane** all fully on screen | | |
| G3 | WIN 1024x768: press every payment button with a finger | Each is reachable and responds | | |
| G4 | WIN 1024x768: **Order Overview** | **Open** and expand buttons on every row are visible and reachable | | |
| G5 | WIN 1024x768: Tables, My Tables, Orders, Kitchen Display, Shifts | No control off-screen | | |
| G6 | WIN 1024x768: touch targets | Fingertip taps hit the right button every time | | |
| G7 | WIN 1024x768: top bar search and page title | Title not squeezed unreadable | | |
| G8 | WIN **1920x1080**: Dashboard, Billing, Order Overview, Kitchen Display | Everything visible; layout uses the space sensibly | | |
| G9 | WIN 1920x1080: kitchen timers from 2 metres | Readable | | |
| G10 | WIN **4K (3840x2160) at 200%** scale: same screens | Everything visible, correct size, not tiny and not cut off | | |
| G11 | WIN: Windows scale 125% and 150% on a laptop | No cut-off controls | | |
| G12 | WIN: resize the window by dragging, or change Windows scale while the app is open | Layout adjusts; nothing becomes unreachable | | |
| G13 | PH **portrait**: sign in, Tables, Order builder, Table details, My orders | Everything fits; no sideways scroll; buttons large enough to tap | | |
| G14 | PH portrait: small phone if you have one (about 360 wide) | "Print KOT" and all buttons visible | | |
| G15 | PH **landscape**: same screens | Everything fits; keyboard does not hide the Send button | | |
| G16 | PH: type in a note field with the on-screen keyboard | Field and Send stay reachable | | |
| G17 | PH: bottom navigation and system gesture bar | Nothing hidden behind the phone's bars or notch | | |
| G18 | TAB **7-inch** portrait and landscape: Tables, Order builder | Fits; layout sensible | | |
| G19 | TAB 7-inch: Kitchen board | Columns and timer chips fit; timer readable | | |
| G20 | TAB **10-inch** portrait and landscape: Kitchen board | Fits; timers readable from 2 metres | | |
| G21 | TAB 10-inch: five summary tiles at the top of the kitchen board | All visible, none cut off | | |
| G22 | PH and TAB: **light** theme | Text and status colours easy to read | | |
| G23 | PH and TAB: **dark** theme (switch phone to dark mode) | Same screens readable; no black-on-black text | | |
| G24 | WIN: light and dark theme on Billing and Kitchen Display | Readable; payment and status colours clear | | |
| G25 | PH: increase Android font size one step | Text grows; nothing cut off or overlapping | | |
| G26 | PH: dim screen in sunlight or a bright room | Key text still readable | | |

---

## H. Printing

**Every item in this section is REQUIRES PHYSICAL PRINTER.** It has never been tested with real paper. Test both widths if you own both.

| # | Do this | Expected result | Result | Notes |
|---|---|---|---|---|
| H1 | **REQUIRES PHYSICAL PRINTER (58 mm):** print a **KOT** for a table order | Prints; text not cut off at the edges | | |
| H2 | **REQUIRES PHYSICAL PRINTER (58 mm):** read the KOT header | Shows **Table**, **Bill** (party letter) and **Chairs** | | |
| H3 | **REQUIRES PHYSICAL PRINTER (58 mm):** read the KOT items | Dish, portion, quantity, notes, Parcel flag all correct | | |
| H4 | **REQUIRES PHYSICAL PRINTER (58 mm):** print the **final invoice** | Fits width; shows Table, Bill and Chairs | | |
| H5 | **REQUIRES PHYSICAL PRINTER (58 mm):** invoice totals vs the screen | Subtotal, tax, discount, round-off, total identical | | |
| H6 | **REQUIRES PHYSICAL PRINTER (80 mm):** print a **KOT** | Prints; text not cut off | | |
| H7 | **REQUIRES PHYSICAL PRINTER (80 mm):** read the KOT header | Shows **Table**, **Bill** and **Chairs** | | |
| H8 | **REQUIRES PHYSICAL PRINTER (80 mm):** print the **final invoice** | Shows Table, Bill and Chairs; GSTIN, invoice number, date correct | | |
| H9 | **REQUIRES PHYSICAL PRINTER (80 mm):** invoice totals vs the screen | Identical | | |
| H10 | **REQUIRES PHYSICAL PRINTER:** print the **pre-payment statement** | Clearly marked as not a final invoice | | |
| H11 | **REQUIRES PHYSICAL PRINTER:** continued order (B15): print KOT for the added dish | Only the new dish prints | | |
| H12 | **REQUIRES PHYSICAL PRINTER:** KOT for a table with two parties | Each party's KOT shows its own Bill letter and Chairs | | |
| H13 | **REQUIRES PHYSICAL PRINTER:** split-by-chair invoices | Each invoice shows its own chairs and amount | | |
| H14 | **REQUIRES PHYSICAL PRINTER:** the printer is switched off; send an order | Clear print error; order still reaches the screen; no silent loss | | |
| H15 | **REQUIRES PHYSICAL PRINTER:** printer comes back on; reprint | Reprint works and is marked as a reprint | | |
| H16 | **REQUIRES PHYSICAL PRINTER:** long dish name and long note | Wraps or trims cleanly; no garbage characters | | |
| H17 | **REQUIRES PHYSICAL PRINTER:** Tamil text or special characters (only if your menu uses them) | Prints correctly. **Not covered by any automated test; failure here is a known unknown, not a regression** | | |
| H18 | **REQUIRES PHYSICAL PRINTER:** KOT prints on the kitchen Windows PC when an order comes from the phone | Prints on the right printer for the station | | |
| H19 | **REQUIRES PHYSICAL PRINTER:** paper width setting matches the printer (58 or 80) | No blank margin and no cut-off | | |
| H20 | **REQUIRES PHYSICAL PRINTER:** paper runs out or cover opens mid-print | App reports a problem; reprint possible | | |

---

## Open issues to record during UAT

| # | Screen / device | What happened | Severity (blocks service / annoying / cosmetic) | Photo kept? |
|---|---|---|---|---|
| 1 | | | | |
| 2 | | | | |
| 3 | | | | |
| 4 | | | | |
| 5 | | | | |

---

## Sign-off

**Result summary (fill in after testing):** Section A __ / 21, B __ / 29, C __ / 23, D __ / 27, E __ / 22, F __ / 22, G __ / 26, H __ / 20 passed.
Items not tested (reason): ______________________________________________

| Name | Role | Date | Verdict (Accepted / Accepted with conditions / Rejected) | Signature |
|---|---|---|---|---|
| | Owner | | | |
| | Floor manager | | | |
| | Technician | | | |

**Conditions or comments:** ______________________________________________

_______________________________________________________________________

**Reminder:** a Pass here does not cover bank or UPI gateway behaviour (not integrated), long-running soak use, or multi-day use. Repeat sections D and F after any software update.
