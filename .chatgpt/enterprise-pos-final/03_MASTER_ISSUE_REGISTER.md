# 03 Master Issue Register

Source audits (2026-12-02, read-only, `main` @ 6e770eb): 09 floor · 11 orders/drafts · 14 kitchen/print · 16 billing ·
17 shift/reports · 18 stock · 21 desktop shell · 22 Android · 05 roles · 26 realtime/security. Each ID's full entry
(evidence file:line, reproduction, root cause, fix, verification) is in the source doc. Every P0 was re-checked in
source by the planner (MergeOrders.cs:111-118, TableDetailsPage.razor:686, ShiftSteps.cs:94 + Bill.cs:440,
Order.cs:91-101).

Severity: **P0** money/data corruption or wrong customer · **P1** core workflow broken / auth bypass · **P2** degraded or
edge · **P3** polish. Status: Open → Fixed (commit) → Verified (test/evidence). Duplicates point to the primary ID.

**Totals:** 150 rows — P0 7, P1 38, P2 67, P3 38 (PERF-001 added by the Phase 16 baseline). Some rows restate another ID (marked "→" or "(= …)"); the P0s
collapse to 6 distinct defects. Phase column = plan in 30.

| ID | Sev | Title | Phase | Status |
|---|---|---|---|---|
| FLR-001 | P0 | Multi-group table opens group A's order as "the table's order" | 2B | Fixed (2B-T5) |
| ORD-001 | P0 | Append retried after a later append runs twice (single LastAppendKey) | 2B | Fixed (2B-T3) |
| DRF-002 | P0 | Another builder on the same slot destroys an uncertain send's draft + key | 2B | Fixed (2B-T6) |
| KIT-001 | P0 | Merge orders cancels in-flight tickets while items stay billable (= FLR-007, ORD-005) | 2B | Fixed (2B-T4) |
| BIL-001 | P0 | Settling a bill force-completes unprepared tickets (= KIT-002) | 2B | Fixed (2B-T2) |
| SHF-001 | P0 | Fully refunded payment drops out while its refund still subtracts (= RPT-001, PAY report) | 2B | Fixed (2B-T1) |
| RPT-001 | P0 | Payments report/day-end wrong after a full refund → SHF-001 | 2B | Fixed (2B-T1) |
| RT-001 | P1 | Android lost-response send duplicated after reopening the builder | 2B | Fixed (2B-T6) |
| ORD-002 | P1 | Android keeps key after 409; server replays stored 409 forever | 2B | Fixed (2B-T6) |
| ORD-004 | P1 | Merge accepts Draft orders → double deduction / unbilled KOT (= STK-003) | 2B | Fixed (2B-T4) |
| ORD-005 | P1 | Merge cancels source tickets, rewrites batch numbers → KIT-001 | 2B | Fixed (2B-T4) |
| STK-003 | P1 | Merge into held draft then submit deducts twice → ORD-004 | 2B | Fixed (2B-T4) |
| KIT-002 | P1 | → BIL-001 | 2B | Fixed (2B-T2) |
| FLR-007 | P1 | MergeOrders destroys kitchen state, no preview (preview part → Phase 5) | 2B/5 | Fixed (2B-T4 kept tickets; 5-T5 preview, reason, versions, OrderConsolidations) |
| KIT-004 | P1 | No real Picked/handover model; Completed conflates pickup, bulk serve, settle | 3 | Part-fixed (Phase 3 T3: PickupKind recorded + exposed); Coded (untested, P8): HandoverCommand `POST api/kitchen/orders/{id}/handover`; cashier consumer coded in P9 |
| KIT-009 | P3 | Legacy intermediate state/buttons; pickup button shown to rejected roles | 3 | Fixed (Phase 3 T2 server + T5 clients) |
| FLR-013 | P2 | Table status + guest count driven by one pointer order | 3 | Fixed (Phase 3 T4) |
| FLR-002 | P1 | Occupancy without chair allocation (desktop, Occupy, reservation seat) | 4 | Part-fixed (Phase 4 T4: chairless orders, reservation and waitlist seating allocate chairs). REMAINDER, not in any Phase 4 task: the desktop keypad "Occupy" (POST api/tables/{id}/occupy) still seats a party with no chairs on a table that has chairs, so a later chair lock on that table can double-seat. The Android Occupy button is only shown for tables without chairs. Fix = point the desktop keypad at POST api/tables/{id}/seat (Phase 7/14 screens) and drop table-level Occupy for chaired tables |
| FLR-003 | P1 | MoveOrder within same table orphans a chair | 4 | Fixed (Phase 4 T1 repair SQL + T5) |
| FLR-004 | P1 | Payment = departure; no paid-still-seated, no cleaning | 4 | Fixed (Phase 4 T2) |
| FLR-008 | P1 | Move/Merge/Split bypass ownership, edit lock, row version | 4 | Fixed (Phase 4 T5; row version required on Move; Merge/Split enforce ownership and edit lock) |
| FLR-010 | P2 | Seating two groups on one table at once → false conflict | 4 | Fixed (Phase 4 T3) |
| FLR-011 | P2 | No command to release/change individual chairs | 4 | Fixed (Phase 4 T5 server; T9 Release chair / Mark departed / Mark chairs clean on Desktop and Android) |
| FLR-012 | P2 | Abandoned drafts hold chairs and bill letters forever | 4 | Fixed (Phase 4 T6) |
| FLR-017 | P2 | Server lets a new group take Reserved/Cleaning chairs | 4 | Fixed (Phase 4 T4) |
| FLR-018 | P2 | Reservation integrity: chair holds, seating, capacity, overlap race | 4 | Part-fixed (Phase 4 T7: ReservationChairs + exclusion constraint, capacity check, named clash, release by reservation; the hold job that reserves chairs when the window opens and multi-table bookings are not built) |
| FLR-019 | P2 | Waitlist "seat" is bookkeeping only | 4 | Fixed (Phase 4 T4) |
| FLR-020 | P2 | OrderItem.ChairId never validated | 4 | Fixed (Phase 4 T4) |
| FLR-022 | P3 | DB chair-conflict message does not name the chair | 4 | Fixed (Phase 4 T3) |
| FLR-024 | P3 | Reducing table capacity deletes allocation history | 4 | Fixed (Phase 4 T8) |
| FLR-025 | P3 | Group A's order id broadcast to every terminal | 4 | Fixed (Phase 4 T8) |
| FLR-005 | P1 | Chair resolution scoped to one table; joined companions chairs unusable | 5 | Fixed (5-T3) |
| FLR-006 | P1 | JoinTables groups never released at settle/cancel | 5 | Fixed (5-T4; group ends with its party, BD-03) |
| FLR-009 | P1 | Equal-share order split rewrites real items (tax/report wrong) (+ STK-011) | 5 | Fixed (5-T7) |
| FLR-014 | P2 | Concurrent merge/join can create a cycle | 5 | Fixed (5-T1: unique open membership per table + TableGroup rules) |
| FLR-015 | P2 | Three overlapping merge workflows with divergent rules | 5 | Fixed (5-T2: merge, join, unjoin, unmerge are adapters over JoinTablesToGroup/RemoveTableFromGroup; consolidation = Task 5) |
| FLR-016 | P2 | MoveOrder leaves merged companions on an empty primary | 5 | Fixed (5-T4: a party holding chairs on joined tables is not moved until they are released; the group ends with the table it leaves) |
| FLR-021 | P2 | Join/merge ignores reservations on the companion | 5 | Fixed (5-T2: TABLE_RESERVED_SOON, manager override) |
| FLR-023 | P3 | Migration backfill risks (partly UNCONFIRMED) | 5 | Part-fixed (5-T1/T7: idempotent backfills tested on seeded rows; real-data check in Phase 21) |
| DRF-001 | P1 | One draft slot per table + one shared takeaway + one shared delivery | 6 | Fixed (6-T1) |
| DRF-003 | P1 | Android cannot resume/edit/send a server-held draft (= ORD-003) | 6 | Fixed (6-T5) |
| ORD-003 | P1 | Android sends server drafts through Append; server refuses | 6 | Fixed (6-T5) |
| DRF-004 | P2 | Drafts not scoped to signed-in user; survive sign-out | 6 | Fixed (6-T1; sign-out hides, does not delete) |
| DRF-005 | P2 | Stale draft restored for the next party at the same table | 6 | Fixed (6-T2) |
| DRF-006 | P2 | Pending-uncertain sends shown as "unsent" | 6 | Fixed (6-T3) |
| DRF-007 | P3 | Table route saves draft under one id, loads under another | 6 | Fixed (6-T1) |
| ORD-007 | P2 | No qty reduction / modifier / note correction after submit (AmendOrderItemCommand) | 8 | Coded (untested, P8) |
| ORD-008 | P2 | No supplemental bill / withdraw path for append after bill request or payment | 6 | Fixed (6-T4 server, 6-merge clients) |
| ORD-009 | P3 | `/orders/{id}/submit` not [Idempotent] | 6 | Fixed (6-T3 server, key optional; 6-merge clients send it) |
| ORD-010 | P3 | Append loser gets generic conflict; cart must be resent by hand | 6 | Fixed (6-T3 server, 6-merge Review & resend) |
| RT-002 | P2 | Android hold and send share one pending key | 6 | Fixed (6-T3) |
| RT-010 | P3 | Android drafts lose order type/delivery details (→ DRF-001) | 6 | Fixed (6-T1) |
| SEC-004 | P2 | Order edit lock enforced only on append | 6 | Fixed (6-T4) |
| KIT-003 | P1 | `/orders/{id}/serve` bypasses pickup authz (Admin/Cashier, all tickets) | 8 | Coded (untested, P8) |
| SEC-005 | P2 | Any waiter can pick up any waiter's ticket | 8 | Coded (untested, P8) |
| KIT-005 | P2 | Recall: single tap, no reason/authz, waiter not told | 8 | Coded (untested, P8) |
| KIT-006 | P2 | Amendments = whole-line cancel only; prepared/wasted not modelled | 8 | Coded (untested, P8) |
| KIT-007 | P2 | Monitoring boards not live for Manager/Admin; Android no poll (= RT-005) | 8 | Coded (untested, P8) |
| RT-005 | P2 | Android kitchen board has no safety-net reload → KIT-007 | 8 | Coded (untested, P8) |
| KIT-008 | P2 | KDS card missing required fields; uncollected ready food never escalated | 8 | Coded (untested, P8) |
| KIT-010 | P3 | KOT header rebuilt from live data (not immutable) | 8 | Coded (untested, P8) |
| ORD-006 | P1 | Cancellation never prints a cancellation slip; original ticket mutated (= PRN-005) | 8 | Coded (untested, P8) |
| PRN-005 | P2 | Cancellations/amendments never print at station → ORD-006 | 8 | Coded (untested, P8) |
| PRN-001 | P1 | KOT auto-print depends on live SignalR; offline kitchen never prints; double print | 8 | Coded (untested, P8) |
| PRN-002 | P1 | Failed first print consumes copy 1 → real first copy says DUPLICATE | 8 | Coded (untested, P8) |
| RT-008 | P3 | Station-bound kitchen screens get all stations after reconnect | 8 | Coded (untested, P17) |
| BIL-009 | P2 | No "no-kitchen" items | 9 | Coded (untested, P9) |
| BIL-010 | P1 | Android has no cashier workspace (scope per BD-17) | 9 | Open - by decision BD-17 (no Android cashier surface; P9 coded nothing; owner to confirm closure) |
| BIL-011 | P2 | Cashier workspace missing destinations; overlapping nav | 9 | Coded (untested, P9) |
| BIL-012 | P2 | Combined billing impossible once any bill is requested | 9 | Coded (untested, P9) |
| PAY-004 | P2 | "Payment successful — receipt not printed" not first-class | 9 | Coded (untested, P9) |
| BIL-002 | P1 | Partly paid bill cannot be corrected/voided/refunded | 10 | Coded (untested, P10) |
| BIL-003 | P2 | Reopening an invoiced bill needs no reason | 10 | Coded (untested, P10) |
| BIL-004 | P1 | Split moves whole lines only; parts can drift from payable | 10 | Coded (untested, P10) |
| BIL-005 | P2 | One bill discount; predefined discounts bypass cashier cap | 10 | Coded (untested, P10) |
| BIL-006 | P2 | Invoice never shows IGST; GSTR-1 does | 10 | Coded (untested, P10) |
| BIL-007 | P2 | Seller identity + HSN read live, not snapshotted (= RPT-006) | 10 | Coded (untested, P10) |
| BIL-008 | P3 | Invoice period uses server local time + calendar year | 10 | Coded (untested, P10) |
| PAY-001 | P1 | Non-cash payments need no shift, carry no shift id (= SHF-003) | 10 | Coded (untested, P10) |
| PAY-002 | P1 | Cash goes to device's shift whoever is signed in (= SHF-002) | 10 | Coded (untested, P10) |
| PAY-003 | P2 | Manual UPI/card indistinguishable from verified gateway | 10 | Coded (untested, P10) - flag only: `PaymentMethod.Verification`; no gateway, no verified-only rule |
| PAY-005 | P3 | Non-cash reconciliation hard-codes UPI and CARD | 10 | Coded (untested, P10) |
| SHF-002 | P1 | → PAY-002 | 10 | Coded (untested, P10) |
| SHF-003 | P1 | → PAY-001 | 10 | Coded (untested, P10) |
| SHF-004 | P1 | Closed (Z) shift reports recomputed live | 10 | Coded (untested, P10) |
| SHF-005 | P1 | Refund after day-end needs day reopen; refunds rewrite sale day | 10 | Coded (untested, P10) |
| SHF-006 | P2 | Cash movements / non-till collections not idempotent | 10 | Coded (untested, P10) |
| SHF-007 | P2 | Variance and reopen leave no adjustment record | 10 | Coded (untested, P10) |
| SHF-008 | P3 | Close/handover ignore bills the cashier still handles | 10 | Coded (untested, P10) |
| STK-001 | P1 | Cancelling an order restocks cooked/served food | 11 | Coded (untested, P11) |
| STK-002 | P1 | Cancelling an item restocks while ticket Preparing | 11 | Coded (untested, P11) |
| STK-006 | P1 | Import "blank tax uses default" — no default → 0% GST | 11 | Coded (untested, P11) |
| STK-004 | P2 | Sold-out switch and stock count share one flag | 11 | Coded (untested, P11) |
| STK-005 | P2 | Import undo deletes ledger rows, overwrites live count | 11 | Coded (untested, P11) |
| STK-007 | P2 | Re-import with stock columns resets live counts mid-service | 11 | Coded (untested, P11) |
| STK-008 | P3 | Tracking-off writes no ledger row | 11 | Coded (untested, P11) |
| STK-009 | P3 | Non-deterministic reservation order (deadlock), stale approx ledger, first shortage only | 11 | Coded (untested, P11) |
| STK-010 | P3 | Docs contradict code/template | 11 | Coded (untested, P11) |
| STK-011 | P3 | Equal-split share lines carry real MenuItemId → phantom restock (→ FLR-009) | 5 | Fixed (5-T7) |
| STK-012 | P3 | Menu export / template round-trip missing; no image/subcategory columns | 11 | Coded (untested, P11) |
| SEC-001 | P1 | Device identity client-asserted + optional → revocation/licence bypass | 12 | Coded (untested, P12; server secret + hash, enrolment, id+secret login, admin reset, Desktop Devices column/Reset; transition mode by default, no mandatory device claim middleware) |
| SEC-002 | P2 | Permission revocation takes ≤60 min; hub groups never re-evaluated | 12 | Coded (untested, P12; claims replaced per request from a 30 s cache, hub groups re-evaluated) |
| SEC-003 | P2 | ~30 endpoints + all realtime audiences use role names | 12 | Coded (untested, P12; every [Authorize(Roles)] gone, perm: hub audiences; ~30 handler-internal role checks remain) |
| SEC-006 | P3 | Approval tokens unbound; anonymous approval endpoint → manager lockout | 12 | Coded (untested, P12; approval endpoint authenticated, token bound to requester + terminal + optional entity) |
| SEC-007 | P3 | Admin passes every policy by role | 12 | Coded (untested, P12; Admin bypass removed, permissions are seeded rows) |
| SEC-008 | P3 | No server-provided action capabilities | 12 | Coded (untested, P12; order + bill capabilities endpoints; order buttons on Android and Desktop, bill buttons on Desktop) |
| SEC-010 | P2 | `.tokcache.json` in history (expired tokens; rotation needs owner OK) | 12 | Part-coded (P12; rotation runbook docs/ops/13 written, NOT executed - history purge and key rotation need owner approval) |
| SEC-011 | P3 | Android cleartext + user CAs trusted (document LAN exception / tighten) | 12 | Coded (untested, P12; Android release no longer trusts user CAs, LAN cleartext documented) |
| SEC-012 | P3 | CI dependency scan covers only Api + Client.Shared | 12 | Coded (untested, P12; CI scan covers every project, never run outside CI) |
| SEC-013 | P3 | Android release keystore password handling | 21 | Open |
| UIX-012 | P3 | Status tokens incomplete; two pairs indistinguishable | 13 | Coded (untested, P13; 12 state tokens; Available = Ready and Occupied = Ordering still share a hue by ruling, told apart by fill/icon/label) |
| UIX-006 | P3 | Nav focus state, fill-only active indicator, focus ring overlap | 13 | Coded (untested, P13) |
| AND-008 | P3 | Reduced-motion coverage partial | 13 | Coded (untested, P13; web CSS + Desktop MotionPolicy; Android WebView setting unverified; progress bar/busy fade keep animating) |
| UIX-001 | P1 | Window minimum 1024×680 exceeds effective screen at 125 %/200 % | 14 | Coded (untested, P14) |
| UIX-002 | P2 | Sidebar never collapses; dead collapse code | 14 | Coded (untested, P14) |
| UIX-003 | P2 | Connection/terminal/version shown 2–3×; duplicate bells | 14 | Coded (untested, P14) |
| UIX-004 | P2 | Top bar lacks breadcrumb, business date, shift, quick actions | 14 | Coded (untested, P14) |
| UIX-005 | P3 | Shell overlays not modal to whole window | 14 | Coded (untested, P14) |
| UIX-007 | P2 | Admin nav flat 35 items; footer ~200 DIP | 14 | Coded (untested, P14) |
| UIX-008 | P2 | Money/time columns left-aligned, sorted as strings | 14 | Coded (untested, P14) |
| UIX-009 | P2 | Grids clip columns at 1024 | 14 | Part-coded (P14; horizontal scrollbar Auto on every grid; overlay drawer below 1200 DIP and column MinWidth trims NOT done) |
| UIX-010 | P3 | Inconsistent loading/empty/error states | 14 | Part-coded (P14; DataPage on 20 of 30 grid views; 8 keep their own handling, others not wrapped; generic empty text) |
| UIX-011 | P3 | Page headers hand-rolled on 30/40 pages | 14 | Part-coded (P14; PageHeader.ShowTitle on the 7 static-title headers; ~30 hand-rolled headers not converted) |
| AND-001 | P2 | No nav rail on tablets; bottom bar stretched | 15 | Coded (untested, P15) |
| AND-002 | P2 | Order builder single-column on tablets | 15 | Coded (untested, P15; master-detail from 720 px, two-pane builder from 1024 px) |
| AND-003 | P2 | Kitchen/waiter top bar overflow at 320/360 px | 15 | Coded (untested, P15) |
| AND-004 | P2 | IME insets ignored under edge-to-edge (UNCONFIRMED) | 15 | Coded (untested, P15; assumes edge-to-edge IME insets, UNCONFIRMED on older Android) |
| AND-005 | P3 | px-only type; pinch zoom disabled (UNCONFIRMED) | 15 | Coded (untested, P15) |
| AND-006 | P3 | Role/multi-role coverage of Android shell | 15 | Part-coded (P15; More sheet lists all roles; waiter/kitchen mode switch and route guards NOT done) |
| AND-007 | P3 | Hardware Back ignores open sheets | 15 | Coded (untested, P15; kitchen overflow menu and notification dropdown not on the back stack) |
| RT-003 | P2 | Desktop table map full reload per event; drop-if-busy without trailing refresh | 17 | Coded (untested, P17) |
| RT-004 | P2 | Android pages: concurrent reloads, last-response-wins | 17 | Coded (untested, P17) |
| RT-006 | P2 | No gap detection for dropped events | 17 | Coded (untested, P17) |
| RT-007 | P2 | Desktop reconnect refresh skips non-IRefreshable pages (order builder) | 17 | Coded (untested, P17) |
| RT-009 | P3 | Reconnected multicast awaits only last handler | 17 | Coded (untested, P17) |
| RPT-002 | P1 | Sales vs collections use different clocks | 18 | Coded (untested, P18) |
| RPT-003 | P1 | GST return dates invoices by settlement; omits unpaid invoices | 18 | Coded (untested, P18) |
| RPT-004 | P2 | Cancellations report drops takeaway/delivery; misstates value | 18 | Coded (untested, P18) |
| RPT-005 | P2 | Floor performance "Orders" not limited to window | 18 | Coded (untested, P18) |
| RPT-006 | P2 | Historical documents read live master data → BIL-007 | 10 | Open |
| RPT-007 | P2 | No outstanding/receivables report | 18 | Coded (untested, P18) |
| RPT-008 | P2 | Day-end mixes shift business day and payment window | 18 | Coded (untested, P18) |
| RPT-009 | P3 | Waiter AOV mixes gross and split parts | 18 | Coded (untested, P18) |
| RPT-010 | P2 | Receipt business date / invoice period ignore cut-off | 18 | Coded (untested, P18) |
| PRN-003 | P2 | One serial print queue per terminal; dead printer delays all | 18 | Coded (untested, P18; per-printer lanes + breaker) |
| PRN-004 | P2 | "Printed" = bytes accepted; no printer status | 18 | Coded (untested, P18) |
| PRN-006 | P2 | No cash drawer support | 18 | Coded (untested, P18) |
| PRN-007 | P2 | Print failure state volatile; Android "Printed" when PDF opens | 18 | Coded (untested, P18) |
| PRN-008 | P3 | Printer routing + duplicate-request gaps | 18 | Coded (untested, P18) |
| PERF-001 | P3 | Finalize serialises: ceiling ≈ 43 bills/s; with ≥ 30 devices flat out p95 2–5 s, worst 25 s (likely the gap-free invoice counter lock; unproven — see 24 §4) | 16 | Coded (untested, P16; cause unproven, mitigation only) |

## Requirement gaps without a defect ID (features to build)
Tracked as checklist items in 31: WT2 waiter dashboard sections (My Tables by ownership, pending pickups, held,
drafts); MT3 joined-table floor visuals; MT5 per-item serving location (done Phase 5); AO2 ordering workspace "existing vs new" (done Phase 6 T6)
panel; CA1/CA3 cashier destinations + three-panel layout; KT2 KDS fields; PS2 till vouchers/handover UI; RP1 chair
occupancy, table turnover, wastage, outstanding reports; PF1 performance baseline harness; SC1 scenario matrix +
full-day simulation; UX9 semantic states Cleaning / Partially paid / Out of service.

## Phase 7-11 status note (2026-12-03, code-only integration)
Rows marked **Coded (untested, Pn)** were implemented in Phases 7-11 on `feature/enterprise-restaurant-pos-final` (head 870d982 plus the integration commits)
with **no tests written or run** and no device/screenshot check. They are NOT Fixed and NOT Verified; they become Fixed only after the Phase 19-20 test
phases. Still Open from those phases: BIL-010 (RT-008, PRN-003, PRN-004, PRN-006 were coded in P17/P18, see below) (closed only by owner decision BD-17).
Requirement gaps coded untested: WT1-WT5 (waiter home, continue order, short-code search, per-ticket pickup; P7), CA1-CA4 and KT2 fields (P8/P9, see rulings in 32).
Evidence: `evidence/p7-notes.md`, `p8-notes.md`, `p9-notes.md`, `p10-notes.md`, `p9-10-merge-notes.md`, `p11-notes.md`.

## Phase 16/17/18 status note (2026-12-03, code-only integration)
Rows marked **Coded (untested, P16/P17/P18)** were implemented in worktrees `p16` (performance), `p17` (realtime + recovery) and `p18` (reports + printing) and merged into
`feature/enterprise-restaurant-pos-final`. **No test was written or run, no device/printer/EXPLAIN check, migration `Phase47_PerfRealtimeReports` never applied to a database.**
They are NOT Fixed and NOT Verified until Phases 19-20. Details: P16 PERF-001 (late invoice number; cause still a hypothesis), PF1/PF3/PF4/PF5/PF7 (no row, plan IDs);
P17 RT-003/004/006/007/008/009 + recovery RC1-RC3; P18 RPT-002/003/004/005/007/008/009/010, MT3 (floor group chairs), PRN-002 (KOT reprint reason), PRN-003/004/006/007/008.
Still Open after these phases: RPT-006 (P10), the Android half of PRN-007 (PDF "Printed"), chair-occupancy report, no Android outstanding report/printer features.
Evidence: `evidence/p16-notes.md`, `p17-notes.md`, `p18-notes.md`.

## Phase 12/13/14/15 status note (2026-12-03, code-only integration)
Rows marked **Coded (untested, P12/P13/P14/P15)** were implemented in worktrees `p12` (roles, permissions, security), `p13` (design system), `p14` (Windows shell + screens) and `p15` (Android responsive) and merged into
`feature/enterprise-restaurant-pos-final` (head 607d745). **No test was written or run, no screenshot, no emulator or device check; migration `Phase48_DeviceSecrets` never applied to a database.** They are NOT Fixed and NOT Verified until Phases 19-20.
Rows marked **Part-coded** have a stated gap and stay open for that gap: SEC-010 (runbook written, rotation/history purge NOT executed, owner approval needed), UIX-009 (scrollbar variant only; no overlay drawer below 1200 DIP, no MinWidth trims),
UIX-010 (DataPage on 20 of 30 grid views), UIX-011 (control + `ShowTitle` on 7 headers; ~30 hand-rolled headers), AND-006 (More sheet lists all roles; no mode switch, no route guards).
Caveats on coded rows: SEC-001 runs in transition mode (`Security.DeviceCredentialsEnforced=false`) and has no mandatory device-claim middleware; SEC-003 leaves ~30 handler-internal `IsInRole` ownership checks; SEC-008 bill capabilities drive Desktop bill buttons only;
UIX-012 keeps Available = Ready and Occupied = Ordering on one hue (ruling); AND-004 is UNCONFIRMED on older Android; AND-008 does not cover the indeterminate progress bar / busy fade.
Also coded untested: BD-23 (adaptive 232/68 sidebar, remembered toggle), UX9 (shared tokens + StatusChip on both clients), and the earlier-phase gaps closed in P14/P15: WT2/WT3 (Desktop waiter home held/drafts/free tables, Frequent chip), BIL-002/BIL-005/PAY-005/SHF-008 Desktop UI (reversal rows, line discount, other-method reconciliation, shift warnings),
BIL-009/BD-18 Quick bill, BIL-011 stacked cashier layout, PRN-008 kitchen printer per station + drawer pin UI, Android manager approval sheet, Restock/Waste choice, seat change "Moved", builder chairs across joined tables, Android menu setup + import (`/menu-admin`).
Evidence: `evidence/p12-notes.md`, `p13-notes.md`, `p14-notes.md`, `p15-notes.md`.
