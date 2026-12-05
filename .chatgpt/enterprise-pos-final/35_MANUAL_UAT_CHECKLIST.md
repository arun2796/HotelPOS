# 35 Manual UAT Checklist: one full multi-device business day (spec §14)

**Status: NOT RUN.** Every box below is open. Nothing in this file has been performed by an agent; no physical device, printer or restaurant user has taken part in any step. Automated tests (08) cover the same rules
in-process; this checklist is the part that needs people, phones, printers and a real network. Use the 0.3.0 build (36 sections 8-11), not the 0.2.0/0.2.1 files; rebuild first if code changed after b5d554d + e40c17d.
Mark each step PASS / FAIL / N/A with initials, time and a note; a FAIL needs a screenshot or log and an entry in the issue list at the end. A step is not "passed" because its automated twin is green.

**Where results live:** wave 2, Windows and Android UI verification, performance + soak, the 0.3.0 build and CI are recorded in 03/15/25/36/37, not here. Wave 2 is merged and 0.3.0 is built (36 sections 8-11), so the precondition "rebuild from the release commit" is met only for the 0.3.0 files; use `C:-personalelease-0.3.0`, and rebuild again if any code changes after it. The 0.3.0 production APK, real printers, phones and the LAN are still missing, so UAT is not ready (37).

## A. Preparation
| # | Step | Expected | Result |
|---|---|---|---|
| A1 | Equipment: 1 laptop (server + Windows cashier terminal), 1 second Windows terminal (kitchen display), 3 Android phones (2 waiters, 1 kitchen) + 1 tablet (manager/kitchen), 2 thermal printers (kitchen, cashier) with a cash drawer, Wi-Fi router, a fixed/reserved laptop address, Wi-Fi profile Private | all reachable; phones open `http://<ip>:5000/api/system/info` | [ ] |
| A2 | Install server installer on the laptop (plugged in, then once on battery), client installer on the second PC, APK on phones (release-signed for production; debug-signed only for this test) | services Running, `/health` Healthy, terminals enrol (device secret shown once) | [ ] |
| A3 | Load sample data or the venue's real menu through Import; set tables with chairs, two kitchen stations, taxes, default tax, GST details, receipt template | import preview shows row errors, apply creates dishes; undo works | [ ] |
| A4 | Users per role (Admin, Manager, 2 Cashiers, 3 Waiters, Kitchen); change admin password; check roles/permissions screen | forced password change; each role sees only its modules | [ ] |
| A5 | `GET api/admin/devices/credential-readiness` lists every terminal enrolled; note `Security.DeviceCredentialsEnforced` state (stays OFF for UAT unless the owner decides) | readiness true only when all enrolled | [ ] |

## B. Opening the day and shift
| # | Step | Expected | Result |
|---|---|---|---|
| B1 | Cashier 1 opens a shift with opening float 2,000 and denominations | shift open, drawer expected = 2,000 | [ ] |
| B2 | A payment attempted by a cashier with no shift (UPI and cash) | refused `SHIFT_REQUIRED` | [ ] |
| B3 | Set stock: Idli 40 exact, Biryani about 50, Grill 4 (kitchen screen) | every device shows the same counts | [ ] |

## C. Seating: independent groups on one table
| # | Step | Expected | Result |
|---|---|---|---|
| C1 | T01 (4 chairs): waiter A seats group A on C1+C2, waiter B group B on C3, a third group on C4, from two phones at once | all three succeed; each sees only its own order | [ ] |
| C2 | Two waiters tap the same free chair at the same moment | one wins; the loser is told which chair, cart kept | [ ] |
| C3 | Tap an occupied chair of another group | message says whose bill; no order of another customer opens | [ ] |
| C4 | Group A pays (full); groups B and C continue | A's chairs show Paid, seated; table not Available; B and C untouched | [ ] |
| C5 | Press Departed for A only after the party leaves; try waiting 30 minutes without pressing | chairs free only on Departed (no timer frees them) | [ ] |
| C6 | Guest leaves early: release one chair; group keeps the rest | only that chair frees | [ ] |
| C7 | Reservation for T02, party arrives; waitlist party seated into free chairs | party takes exactly its chairs; reserved chairs held within 60 min of start | [ ] |
| C8 | Leave without ordering (seat then release an empty party) | chairs free, no stray draft | [ ] |

## D. Merged tables
| # | Step | Expected | Result |
|---|---|---|---|
| D1 | Join T01 (4) + T02 (6) for 10 guests; order from both tables | ONE order, ONE bill; both tables stay visible and linked; chairs T01-C1..T02-C6 | [ ] |
| D2 | Open T02 | leads to the party order, never a second order | [ ] |
| D3 | Kitchen ticket lists dishes per serving table | KOT: T01 Dosa x4, T02 Idli x6 | [ ] |
| D4 | Pay by cash part + card rest; Departed | both tables free and independent again; group closed | [ ] |
| D5 | Refused joins (bill requested, part-paid, unrelated occupied table) and combine of two existing orders with preview | refusals explain why; preview first, original KOTs kept | [ ] |

## E. Orders: additional orders, drafts, cashier claims
| # | Step | Expected | Result |
|---|---|---|---|
| E1 | Add items three times to one visit (Idli+Dosa, then Dosas, then Coffee) | KOT#001/#002/#003; kitchen sees only new items; stock deducted only for new quantity | [ ] |
| E2 | Waiter and manager add to the same order at once | both batches land, no duplicate KOT | [ ] |
| E3 | Hold a draft, sign out, sign in as another user | draft not visible to the other user; visible again for the owner | [ ] |
| E4 | Lose the reply on a send (switch Wi-Fi off just after Send), reopen the builder | "Check status" finds the committed order; no duplicate | [ ] |
| E5 | Request bill, then waiter adds a dish | refused until the bill is withdrawn; withdraw then append, one bill | [ ] |
| E6 | After full payment the party orders more | supplemental order with its own KOT and bill | [ ] |
| E7 | Cashier opens a bill; a second cashier tries to claim it; first cashier's terminal is switched off; wait for claim expiry; waiter appends while cashier views | second cashier refused until release or expiry; stale amount not silently accepted | [ ] |

## F. Multiple kitchen stations
| # | Step | Expected | Result |
|---|---|---|---|
| F1 | One order with dishes for station 1 and 2 | one ticket per station, each prints at its own printer | [ ] |
| F2 | Station 2 marks Ready first; station 1 later | partial readiness shown; only ready batch can be picked up | [ ] |
| F3 | Accidental Ready then recall with reason (and manager approval if configured) | ticket back to Preparing; waiter told | [ ] |
| F4 | Cancel an item before prep, during prep, after prep | restock only before prep; others written off with reason and manager | [ ] |
| F5 | Order-level cooking note typed in the review sheet | shows on the board card and on the printed KOT | [ ] |

## G. Pickup, live stock and kitchen disruption
| # | Step | Expected | Result |
|---|---|---|---|
| G1 | Waiter confirms pickup of one ready ticket | only that ticket becomes Picked; another waiter cannot (403); manager override audited | [ ] |
| G2 | Pay a dine-in bill while food is still Ready on the pass | payment does not confirm collection; ticket stays until pickup | [ ] |
| G3 | Takeaway: pay when Ready, then counter handover by the cashier | handover completes the order; kitchen role cannot hand over | [ ] |
| G4 | 14 waiters race for the last portions (use all phones, repeat) | never oversold; message "Only N portions available", cart kept | [ ] |
| G5 | Refill / correction / sold-out switch on the kitchen screen | all devices update without refresh; switched-off dish stays off after refill | [ ] |
| G6 | Kitchen station screen disconnects and reconnects; kitchen app restarted mid-service | tickets and counts recovered; no ticket lost or duplicated | [ ] |

## H. Cashier: direct orders, mixed payments, refunds
| # | Step | Expected | Result |
|---|---|---|---|
| H1 | Cashier direct takeaway; several simultaneous takeaways; quick bill for items needing no kitchen | each separate; KOT only for prepared items | [ ] |
| H2 | Pay 5,000 cash + 8,000 UPI + 3,000 card across bills; cash 100 above due with tendered amount | change correct; UPI/card in reconciliation, not in the drawer; typing 99999 for cash without received amount is refused (rule D1, owner to confirm) | [ ] |
| H3 | Split by chair / by quantity / equal; combined bill of two orders | parts sum exactly to payable | [ ] |
| H4 | Discount over the cashier cap | needs manager approval; approver recorded | [ ] |
| H5 | Refund 500 cash on a settled bill; refund in a later shift; second refund retry | refund recorded in the current shift; no duplicate; drawer expected 2,000 + 5,000 - 500 + pay-in 200 - pay-out 300 = 6,400 | [ ] |
| H6 | Payment retried after a lost response | one payment | [ ] |
| H7 | Cashier changes terminal with a shift open; closes shift with shortage and excess | shift belongs to its cashier; variance becomes an adjustment visible in Z report and Day End | [ ] |

## I. Physical printing and cash drawer
| # | Step | Expected | Result |
|---|---|---|---|
| I1 | Kitchen KOT auto-prints at the right station; reprint says DUPLICATE/REPRINT; amendment and cancellation slips are distinguishable | original, amendment, reprint clearly different | [ ] |
| I2 | Receipt prints after payment; drawer opens; reprint | correct GST lines, totals, seller block | [ ] |
| I3 | Unplug the receipt printer, then pay | "Payment successful - receipt not printed"; reprint later; no second charge | [ ] |
| I4 | Printer out of paper, offline, wrong port; two stations, one printer dead | other station still prints; job status truthful | [ ] |
| I5 | Print test and PDF preview | works | [ ] |

## J. Network: internet down, LAN up, Wi-Fi interruption
| # | Step | Expected | Result |
|---|---|---|---|
| J1 | Unplug the router's internet uplink for 30 minutes during service | everything works; nothing needs the internet | [ ] |
| J2 | Switch a waiter phone's Wi-Fi off mid-order and on again | clear disconnected state; draft kept; on return the order/floor refresh, no duplicate send | [ ] |
| J3 | Wi-Fi off on the kitchen tablet for 2 minutes | board reloads after reconnect; missed tickets appear | [ ] |
| J4 | Phone on Public/guest Wi-Fi | clear "no server answered" message; fix by Private profile | [ ] |
| J5 | Laptop address changed (DHCP) | HTTPS fails until certificate renewed; HTTP works | [ ] |

## K. Restarts and the two skipped live Desktop E2E tests
| # | Step | Expected | Result |
|---|---|---|---|
| K1 | Restart a Windows client mid-order; kill an Android app mid-order | drafts and pending sends recovered | [ ] |
| K2 | Restart the server service during service (orders, payments in flight) | clients reconnect, resync; no duplicate order/KOT/payment/invoice; uncertain payments reconciled before retry | [ ] |
| K3 | Restart PostgreSQL service | API recovers; clients reconnect | [ ] |
| K4 | **Skipped test 1:** `EndToEnd/ApiProcess.cs` end-to-end test (`ConnectionResilienceTests.ServerOutage_...`): set `HOTELPOS_E2E=1` with PostgreSQL and a built `HotelPOS.Api`, run `dotnet test tests/HotelPOS.Desktop.Tests --filter ConnectionResilience` | passes: client reports outage, reconnects automatically, resyncs | [ ] |
| K5 | **Skipped test 2:** `LiveFlowScreenshots.CashierAndAdminFlow_AgainstTheRunningApi`: set `HOTELPOS_LIVE_SCREENS=1` with a seeded Development API on :5000 | passes; screenshots reviewed by a person | [ ] |

## L. Backup and recovery
| # | Step | Expected | Result |
|---|---|---|---|
| L1 | Take a backup; restore it into a scratch database; compare bills, payments, invoice numbers | identical facts | [ ] |
| L2 | Upgrade install over a previous version with real data after a backup | migrations apply; money and invoice facts unchanged; `Cash.AttributionCutoverUtc` = deploy time | [ ] |
| L3 | Uninstall keeps data; reinstall attaches to it | data intact | [ ] |

## M. Day end and reports
| # | Step | Expected | Result |
|---|---|---|---|
| M1 | Day End checks with an uncollected ticket and an open bill | blocked / needs a reason, not silent | [ ] |
| M2 | Complete Day End; view exceptions (no-shift payments), adjustments, outstanding; take backup | Z reports unchanged afterwards; refund next day posts to the refund's day | [ ] |
| M3 | Reports: daily, payments by method, GST, cancellations; joined-table order counted once; Excel/PDF match | totals reconcile to the raw payments | [ ] |
| M4 | Re-check historical invoice after changing restaurant GSTIN/dish price | issued invoice unchanged | [ ] |

## N. Sign-off
Owner/venue sign-off name, date, build number, devices used, list of FAILs and their issue IDs: ______________________. UAT approval is a gate of 37 verdict 3 and 4.
