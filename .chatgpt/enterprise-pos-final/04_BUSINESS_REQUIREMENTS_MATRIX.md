# 04 Business Requirements Matrix

Source: owner's master prompt "HotelPOS — Ultimate Enterprise Restaurant POS Transformation" (2026-12-02, §1–36).
This file is the durable, condensed copy of that prompt. Every concrete value from it is kept. Requirement IDs are
referenced by the plan (30), checklist (31) and scenario matrix (08). Status is tracked in 31, not here.
**Verification status of every ID below (reconciled 2026-12-04): see `13_REQUIREMENT_VERIFICATION_MATRIX.md`.** This file stays the requirement text; 31 no longer carries status by itself.

## G — Global constraints (apply to every phase)
- G1 Two end-user apps only: Windows WPF (MVVM, .NET 10) and Android .NET MAUI Blazor Hybrid. No Blazor WASM, PWA, browser POS or new frontend framework. Keep shared Razor components + native WebView.
- G2 Keep: ASP.NET Core 10 Web API, PostgreSQL, EF Core, CQRS/MediatR, JWT, role+permission authz, SignalR, ESC/POS, PDF/Excel, licensing + update mechanisms.
- G3 Existing application: do not rebuild, do not remove working features, no unnecessary frameworks, no redundant screens, no overengineering, no duplicated business rules.
- G4 One central server + PostgreSQL on restaurant LAN/Wi-Fi; core operations never need internet; server is the source of truth for stock, chair availability, accepted orders, invoice totals, completed payments.
- G5 Separate concepts (no single overloaded status / table-level order pointer as authority): physical table, physical chair, customer visit/group, table-join group, order, order item, additional-order batch, kitchen ticket, bill, payment, cash shift, stock movement, print job.
- G6 Do not weaken authorization or valid test assertions; no fake tests/screenshots; no hiding failures with retries/timeouts; reproduce before claiming fixed.
- G7 Never silently modify historical financial records; no destructive DB ops, production deploy, secret rotation, history rewrite or merge to main without owner approval.
- G8 Backward-compatible safe migrations; preserve historical data and API compatibility where possible.
- G9 Branch `feature/enterprise-restaurant-pos-final` from `main` (6e770eb). Docs in `.chatgpt/enterprise-pos-final/`, evidence in `.chatgpt/enterprise-pos-final/evidence/`.
- G10 Ambiguous rule → keep existing valid behaviour or safest compatible default, record in 38_BUSINESS_DECISION_REGISTER. Ask owner only for policy changes, destructive/irreversible ops, prod credentials, prod deploy.
- G11 Every phase: inspect → find issues → reproduce → define expected → deps → root-cause fix → build → tests → regression → security/perf review → evidence → update 32 state → blockers → meaningful commit.

## TC — Tables, chairs, customer groups (§5)
- TC1 One table, many independent groups. Example T01 (4 chairs): A = C1+C2, B = C3, C = C4 → 3 independent orders, bills (or bill accounts), KOT histories, waiter ownership, payment status, outstanding balance.
- TC2 Occupied chairs not selectable for a new group (shown unavailable or omitted); free chairs stay selectable.
- TC3 Floor overview shows each occupied chair's group/bill identity; tapping an occupied chair opens that group's order (if authorized). Never redirect to an unrelated customer's order.
- TC4 Chair identity = physical chair ID, not displayed number.
- TC5 Concurrent allocation of one chair is impossible — enforced by DB/transaction, not UI. On conflict: reject, keep the unsent cart, refresh availability, name the unavailable chair, let waiter pick another.
- TC6 Paying Bill A releases only A's chairs (per departure/cleaning policy); B and C orders, bills, KOTs untouched; table not shown free while others remain; accurate occupied/free counts.
- TC7 Scenarios: join existing group; change chair; one customer leaves early; add chairs to group; move group to another table; two groups share a table; separate bills; several groups → one combined bill; leave without ordering; pay but stay seated; chair needs cleaning; table out of service; reservation arrives while another group seated; held order blocks a chair; abandoned draft / expired lock recovery.
- TC8 Payment completion is distinct from physical departure where applicable.

## MT — Merged / joined tables (§6)
- MT1 10 guests, T01 (4) + T02 (6): Merge/Join combines operationally only. Both tables stay separate physical tables, visible, same positions/numbers. Combined capacity 10; 4 on T01, 6 on T02; one customer visit; ONE primary order (#101), ONE bill (A) unless explicitly split; items added from either table append to #101; KOTs keep actual serving location; settlement releases the right chairs on both tables.
- MT2 Opening T01 or T02 leads to #101. Never auto-create a second order for T02.
- MT3 Floor map per joined table: own number, own capacity, own occupied count, shared group id, shared order no, joined indicator, primary-table reference, status. Visually linked, never replaced by one big table. Combined guests/amount shown only where appropriate; never double-count the shared order in floor summaries or reports.
- MT4 Cross-table chair allocation: chair resolution must not be scoped to one table ID; qualified chair identities T01-C1, T01-C2, T02-C1…; validate every chair against the active join group.
- MT5 Optional per-item serving location on one order/KOT (KOT #001: T01 Dosa×4, T02 Idli×6). One combined bill; never split the commercial order because serving location differs.
- MT6 Merge cases: 2 empty tables; 3+ empty tables; add empty table to occupied group; same group already has separate orders; orders with unfinished KOTs; with completed KOTs; groups of different waiters; after unpaid bill request; after partial payment (attempt); after full settlement (attempt); unrelated occupied table (reject); reserved table; out-of-service table; duplicate merge; cyclic/nested merge; simultaneous merges from two terminals.
- MT7 Never silently merge unrelated customers. Consolidating existing active orders = explicit authorized workflow with preview + confirmation; keep original order and KOT references; no second stock deduction; no replacement kitchen instructions for prepared items.
- MT8 Unmerge only when no conflicting active orders/occupied chairs; seated customers need move/split/reassign first; no orphaned chairs/tickets/bills/payments; after departure tables return to independent availability and capacity per policy.
- MT9 Reconcile JoinTables.cs, MergeTables.cs, MergeOrders.cs, MoveOrder.cs, AssignOrderChairs.cs, ChairLifecycle.cs, Table/Order entities, TableJoin persistence, desktop map, Android floor map, chair picker, settlement, release, realtime chair/table events into ONE consistent rule set; keep history + API compatibility.

## AO — Additional ordering (§7)
- AO1 Same visit, many batches: Order #101 KOT#001 (Idli×4, Dosa×2) → KOT#002 (Dosa×2 only) → KOT#003 (Coffee×2). Same group, same order, one outstanding bill, only new items to kitchen, earlier items unchanged, stock deducted only for new qty. Same across merged tables.
- AO2 Ordering workspace shows: table or join group, bill letter, chairs, order no, waiter, existing items, existing KOT batches, new unsent items, existing subtotal, new subtotal, combined estimate. Sent items are not editable cart lines. One prominent "Add More Items" action. Same terms on Windows and Android.
- AO3 Append allowed when order is Submitted, Preparing, Partially ready, Ready, Picked/served. Draft → edit directly (no append batch). Bill requested unpaid → authorized withdraw/reopen first. Invoice finalized → financial correction policy. Partially/fully paid → keep history, authorized supplemental bill/adjustment. Never silently alter completed invoices.
- AO4 Concurrency/ownership: original waiter, other authorized waiter, cashier at counter, manager override, two staff concurrently, group transferred to another waiter → no lost updates, no unauthorized edits, no duplicate KOT.
- AO5 Durable idempotency (AppendOrderItems.cs, Order.LastAppendKey, recovery): A commits + response lost; B commits; A retried; server restarts; middleware retention expires; device retries again → A never duplicates items or stock movements. Durable business-operation identity.

## DR — Drafts, held orders, session isolation (§8)
- DR1 Android DraftStore (table-keyed, shared takeaway/delivery keys) and Windows local drafts must support independent drafts per: customer group at same table, table, joined group, each takeaway, each delivery, each active order's append, each authenticated staff member.
- DR2 Distinguish local unsent draft / server-held order / submitted order / pending uncertain submission.
- DR3 Drafts survive navigation, restart, network loss; not visible to another user after logout/switch; opening customer B never overwrites customer A's append; stale draft never applied to a new occupant of the same table.

## WT — Waiter workflow (§9)
- WT1 Flow: Sign in → My Tables / All Tables → customer group or free chairs → items → review → Place Order → kitchen tracking → Confirm Pickup → Continue Order or Request Bill.
- WT2 Dashboard: my groups, my tables, available tables, pending KOTs, ready food, pending pickups, requested bills, held orders, local drafts, connection status. My Tables = authenticated ownership; All Tables subject to permission.
- WT3 Fast ordering: search by name/short code, category/subcategory, frequent, favourites, images where useful, portion, qty ±, modifiers, notes, parcel, live available qty, sold-out, sticky cart total, fast review. Minimal navigation/dialogs; continuing an order never re-asks table/bill/chairs.
- WT4 Pickup: separate ready batches; confirm only that ticket (or authorized group); unfinished tickets cannot be confirmed; Picked + history; newly ready food appears without manual refresh.
- WT5 Bill request is per customer group (not whole table): persistent pre-payment bill with GST, discounts, parcel charges, totals → cashier queue; payment-pending status; preview/print if authorized; waiter has no payment/refund capability.

## KT — Kitchen (§10, §11)
- KT1 Flow exactly New → Accept → Preparing → Ready → Waiter Confirm Pickup → Picked. Place Order auto-routes to the station. Accept = Preparing immediately (no separate Start). Ready notifies waiter immediately. No extra buttons.
- KT2 KDS columns New / Preparing / Ready-waiting-for-pickup / Picked history. Ticket shows order no, KOT no, batch no, table or join group, serving table, chairs, bill identity, waiter, qty, portion, modifiers, notes, parcel, order age, prep duration, delayed flag.
- KT3 Scenarios: simultaneous orders; append batch; same item in different batches; multiple stations; partial and out-of-order readiness; collect only ready batch; accidental Ready + authorized recall; cancel before prep; cancel during prep; prepared food cancelled; wasted; kitchen out of stock; station disconnect/restart; ready food not collected; takeaway direct collection = explicit authorized audited handover (no fictional waiter pickup).
- KT4 Roles: kitchen Accept/Ready; authorized waiter/manager confirms pickup; alternative handover configured + audited; admin kitchen monitor read-only; kitchen cannot change bills/payments.
- KT5 Every initial/additional submission creates KOT records routed per station; earlier items never resent. Amendments: additional KOT, cancellation KOT, qty-reduction, modifier correction, note amendment, reprint, printer retry; originals/amendments/reprints clearly distinguished; immutable original history; reprint never causes duplicate preparation; identifiers consistent across KDS, printed KOT, waiter view, cashier, reports.

## CA — Cashier workspace (§12)
- CA1 Actions: New Order, Quick Bill, Dine-in, Takeaway, Active Orders, Held Orders, Continue Existing Order, Pending Bills, Partially Paid, Closed Bills, Refunds, Cash Shift. Consolidate overlapping nav destinations.
- CA2 Direct orders: dine-in at counter, takeaway, several simultaneous takeaways, held, existing table customer adds food, existing joined-table customer, items not needing kitchen, advance/pay-before-prep where supported. Same KOT/stock rules whoever creates the order.
- CA3 Layout: left = bill queue, active orders, search, filters, customer/table context; centre = order items, qty, portion, discounts, GST, parcel, subtotal, total, add-items; right = method, due, received, change, outstanding, reference, Pay, Pay and Print, Preview. Adapts to small laptops and touch; payment controls never hidden off-screen.
- CA4 Scenarios: queue of customers; hold; change before payment; waiter appends while cashier views (no stale amount silently accepted); claim; second cashier claims same bill; claim owner disconnects; claim expires; wrong bill opened; method change; partial; split; combined; cash > due + change; non-cash failure; payment ok + print fail; duplicate Pay clicks.

## BL — Billing, GST, invoices (§13)
- BL1 Server computes all totals: item, portion, qty, modifiers, packaging, configured tax treatment, CGST+SGST where applicable, %/fixed/item/bill discounts, manager-approved discounts, rounding, split, partial, mixed, refunds, voids, authorized corrections.
- BL2 Pre-payment bill ≠ statutory invoice; invoice timing validated against GST/business rules; never assume one tax rate; snapshot item price, tax rate, name, discount, invoice info — menu edits never change committed records.
- BL3 Split: equal, by chair, by group, by items, qty across customers, separate payments on one bill; sums reconcile exactly to payable; mixed payment ≠ separate bills.
- BL4 Reopen: unpaid-bill reopen must not mark unfinished KOTs served; kitchen/serving state derived from tickets; explicit authorization + reason; settled invoices never silently reopened/modified.
- BL5 Payment ok + print fail → "Payment Successful — Receipt Not Printed", reprint allowed, no second charge, no new invoice.

## PS — Payments and cash shift (§14)
- PS1 Methods: cash, UPI, card, mixed, partial, other configured. Manually recorded external UPI/card clearly different from verified gateway transactions; never claim confirmation without evidence.
- PS2 Shift: opening cash, cash/UPI/card/other collections, refunds by method, pay-in, pay-out, till vouchers, denominations, expected vs actual cash, variance, non-cash reconciliation, handover, close, authorized force close, history.
- PS3 Recommended policy: payment collection requires an active authorized cashier shift for every method; any exception explicit, authorized, audited. Explicit payment→shift attribution for new transactions (no device+timestamp guessing).
- PS4 Expected physical cash counts only cash: opening 2000 + cash 5000 − cash refunds 500 + pay-in 200 − pay-out 300 = **6400**; UPI 8000 and card 3000 visible in reconciliation, not in drawer.
- PS5 Exceptions: refund in later shift; refund after day-end; cashier changes terminal; logout with open shift; multiple cashiers; handover; payment during shift closing; duplicate refund retry; partial payment recovery; payment ok + response lost; server restart mid-payment; shortage; excess; trading past midnight. Closed shift reports never silently change; traceable adjustment records.

## ST — Menu, portions, live stock (§15)
- ST1 Keep menu, category, subcategory, modifiers, images, portions. Independently priced portions: quarter, half, full, unit, 250 g, 500 g, 1 kg, other. Default stock rule 1 count per portion sold; keep count-based items; optional measured-unit tracking only per item with explicit config; never reinterpret existing stock data.
- ST2 Live stock: exact qty, approximate qty, no tracking, sold out, refill, correction, availability toggle, audit history. Examples Idli 40, Biryani ≈50, Grill 4. All devices show the server qty.
- ST3 Deduct once when the order is committed for preparation/fulfilment. Never on: cart add, KOT reprint, kitchen accept, bill preview, payment, merge/transfer of submitted orders.
- ST4 Overselling: concurrent last-portion orders → transactional validation, never negative exact stock, message like "Only 2 portions available", cart kept for correction.
- ST5 Distinguish unprepared cancel, prepared cancel, wasted, returned, refund without physical return; never auto-restock consumed/wasted; auditable stock ledger.
- ST6 Excel import/export templates consistent for portion, image, category, subcategory, price, tax, packaging, stock; fix doc-vs-template discrepancies; menu edits while an order is open do not change committed items.

## RL — Roles and authorization (§16)
- RL1 Admin: dashboard, tables/chairs, sections/floor, menu, users, roles/permissions, devices, printers, settings, GST, reports, audit logs, backup/restore, licensing, updates; kitchen monitor read-only. Do not reintroduce inventory ERP, recipes, loyalty, branches.
- RL2 Manager: ops dashboard, live tables, active groups, waiter assignment, kitchen monitor, order/bill exceptions, cancellation/discount/refund approval, shift supervision, reports, day-end checks.
- RL3 Cashier: direct ordering, billing, active/held orders, payments, authorized discounts, refunds, cash drawer, shift reconciliation, receipts.
- RL4 Waiter: My Tables, All Tables, chair selection, group ordering, joins and permitted moves, additional items, kitchen tracking, pickup confirmation, bill requests.
- RL5 Kitchen: station tickets, Accept, Ready, waiting for pickup, picked history, live availability, refills, sold-out control.
- RL6 Enforce at API + domain (not hidden nav): direct API, deep links, cross-waiter edit, cross-terminal, station permissions, SignalR groups, multi-role users, admin monitor mode, expired sessions, revoked permissions, disabled users, disabled devices, manager override, order edit locks, bill claim locks. Server-provided action capabilities so both clients show the same valid actions.

## UX — UI/UX, shells, design system, devices (§17–21)
- UX1 Audit every journey for: misalignment, inconsistent sidebar widths, margins/padding, broken nav, misleading labels, invalid visible actions, duplicate buttons, weak hierarchy, excess scrolling, hidden payment controls, unreachable footer buttons, overflowing grids, inconsistent type, slow transitions, excess spinners, unnecessary dialogs, wrong empty states, inconsistent light/dark. Improve the existing design system, no per-screen styles.
- UX2 Desktop sidebar (ShellView.xaml, MainWindow.xaml, nav registration): consistent icon/text alignment, equal item heights, group spacing, clear active indicator, submenu indentation, icon sizes, hover/focus, scrollable nav, anchored footer, long restaurant/user/role names. Starting points (not hardcoded): expanded ≈220–240 DIP, compact rail ≈64–72 DIP; adaptive to logical width; collapse on small windows; tooltips/accessible names when collapsed; never clips content or hides payment actions.
- UX3 Top bar: current page, breadcrumb where useful, search, notifications, connection, business date, cashier shift status, quick actions; no overflow at small sizes; lower-priority items collapse.
- UX4 Footer/status bar: terminal + connection info, user controls + logout reachable, never covers content, no duplicate status indicators, long version/server/terminal names handled.
- UX5 Content: consistent headers, toolbars, card spacing, tables, action placement; max width for forms, flexible for workspaces; grids with sort, search, filters, column + numeric alignment, pagination/virtualization, loading, empty, error recovery.
- UX6 Android phone: compact app bar, consistent back, bottom nav for primary role actions, sticky cart/submit, readable table cards, accessible chair selection, search, category chips, bottom sheets, full-screen forms, loading/offline states; primary actions visible with keyboard open; respect system nav, cutouts, safe-area; no lost cart/order context on back, rotation, suspension.
- UX7 Android tablet: nav rail or adaptive sidebar, master-detail, multi-column table map, menu + cart side by side, kitchen boards, landscape, larger controls; no stretched phone cards.
- UX8 Kitchen tablet: large order/table numbers, clear KOT batch labels, large qty, distance-readable timers, large Accept/Ready, clear waiting-for-pickup, high contrast, minimal distraction.
- UX9 Shared design system across WPF + Android, existing tokens: neutral surfaces, charcoal/navy nav, restrained emerald/green accent, semantic status colours, consistent type, subtle borders, limited shadows, consistent radii, minimal animation; light + dark; states Available, Occupied, Reserved, Preparing, Ready, Payment pending, Partially paid, Completed, Cleaning, Out of service, Offline, Error — never colour-only (label + icon); accessible contrast, font sizes, focus, touch targets; spacing 4/8/12/16/24; keep theme preference; respect reduced motion; animations never delay work.
- UX10 Windows test matrix: 1024×768, 1280×720, 1366×768, 1600×900, 1920×1080, 2560×1440, 3840×2160 at 100/125/150/175/200 %; resize, maximized, touch; logical DPI-aware sizing.
- UX11 Android test matrix: 320×568, 360×640, 375×812, 393×852, 412×915, 600×960, 800×1280, 960×600, 1280×800; small/large phones, 7/10/12-inch tablets, portrait/landscape, large font scale, keyboard visible, long content, system insets. No clipped text, overlaps, inaccessible primary buttons, horizontal overflow, footer over content, sidebar mismatch, broken nav after resize. Real Windows + Android screenshots where the environment permits; automated checks alone are not sufficient.

## PF — Performance (§22)
- PF1 Baseline before optimizing (cold and warm separately; record hardware, network, dataset, concurrency): startup, login, dashboard, table map, sidebar nav, screen switch, menu load, menu search, chair selection, cart, order submit, append submit, KOT delivery, kitchen status, bill generation, payment, reports, printer, SignalR sync, memory, CPU, DB query time.
- PF2 Targets (engineering targets on documented LAN/hardware, not claims): local feedback ≤100 ms; chair select + cart ≤100 ms; warm nav ≤250 ms; cached menu search ≤200 ms; dashboard + table map refresh ≤500 ms p95; order submit ≤750 ms p95; append ≤750 ms p95; kitchen event ≤500 ms p95 after commit; bill generation ≤750 ms p95; payment recording ≤1 s p95; common reports ≤2 s p95; warm startup ≤3 s; cold startup ≤5 s where achievable. External I/O (bank, printing) measured separately. Missed target → document measurement, root cause, remediation. No fake success messages.
- PF3 Backend: N+1, missing indexes (no indiscriminate indexes; use PostgreSQL plans), excess Include, over-fetching, round trips, repeated permission queries, report queries, payload size, duplicate requests, serialization, long transactions, lock contention, logging, connection pool. DTO projections, pagination. Never trade correctness for speed.
- PF4 Desktop: UI-thread blocking, sync network, notification storms, collection recreation, layout passes, repeated nav init, heavy trees, converters, image decoding, animations, repeated resource loads, leaks, undisposed handlers, duplicate SignalR subscriptions; async I/O, virtualization, batched updates, cancel obsolete requests on navigate-away.
- PF5 Android: MAUI startup, Blazor Hybrid init, rerendering, JS interop, DOM size, CSS cost, API calls, images, local storage, WebView lifecycle, duplicate subscriptions, background/foreground, leaks; virtualization, lazy images, local menu cache, cancellation; never re-download full menu/floor per item tap.
- PF6 Realtime: incremental updates, coalesce bursts, no concurrent duplicate refresh, order/stock/table/bill versions, full re-fetch after reconnect/gap, all devices converge.
- PF7 Load profiles: 10 tables/5 devices; 30/15; 60/30; stress 100/50; menus 200/500/1000 items. Simulate orders, appends, kitchen transitions, stock, chair allocation, merges, concurrent payments, bill requests, reports, reconnection; sustained + soak; record p50/p95/p99, errors, throughput, CPU, memory, DB connections, lock contention. Isolated environment only, never production without approval.

## RC — Offline, sync, crash recovery (§23)
- RC1 No internet needed while local server + LAN work. Server unavailable → clear disconnected state; keep safe drafts and pending-operation identity; never falsely confirm acceptance or payment; stale chair/stock never authoritative; safe recovery on reconnect.
- RC2 Handle: Wi-Fi drop, SignalR down + HTTP up, device restart, Android app killed, Windows crash, server restart, DB restart, lost HTTP response after commit, duplicate retry, delayed event, out-of-order event, session expiry, order lock expiry, bill claim expiry.
- RC3 No duplicate order, KOT, stock movement, bill, invoice, payment, refund. Uncertain financial op → reconcile existing op before another payment attempt.

## RS — Reservations and waiting list (§24)
- RS1 Walk-in, advance reservation, early, late, no-show, reserved table becomes occupied, extra seating, larger group, group needing joined tables, waitlist promotion, cancellation, expiry, table cleaning. Reservations never conflict with real chair allocation; never promise unavailable seats; simple for staff.

## PR — Printing and hardware (§25)
- PR1 Kitchen thermal, cashier thermal, network printers, local printers, cash drawer, PDF preview, receipt reprint, KOT reprint, printer test, connectivity status.
- PR2 Offline, no paper, timeout, reconnect, multiple station printers, wrong config, duplicate print request, server ok + print fail. Never block unrelated work; reliable print-job status + recovery; financial/order integrity independent of printing.

## RP — Reports (§26)
- RP1 Daily, hourly, item, category, portion, waiter performance, kitchen performance, table occupancy, chair occupancy, table turnover, AOV, payment method, discounts, cancellations, refunds, GST, cash shift, day-end, stock movements, wastage, outstanding bills.
- RP2 Joined-table orders counted once; split/merged reconcile; historical reports preserved; business date, local timezone, overnight consistent; PDF/Excel exports match transactions.

## SE — Security revalidation (§27)
- SE1 Re-verify against current source (no assumed closures): committed auth caches (.tokcache.json in history), token/secret exposure, JWT validation, session revocation, passwords, role enforcement, SignalR authz, device authz, idempotency, order ownership, bill ownership, kitchen pickup ownership, realtime recovery, LAN transport security, build enforcement, dependency vulns, audit logging, backup security, installer + release signing, GitHub Actions, branch protection.
- SE2 No credentials in reports/logs; no history rewrite or prod secret rotation without approval; trusted HTTPS in production where feasible; any approved LAN cleartext exception documented with implications.

## SC — Scenario matrix and testing (§28, §29)
- SC1 Executable scenario matrix (08) covering seating, merged-table, order, kitchen, cashier, recovery families listed in §28, plus the 22-step full business-day simulation (open → sign-in → shift → stock → arrivals → shared tables → joined tables → orders → appends → kitchen → pickups → bill requests → takeaways → split/combined → mixed payments → refunds/cancellations → chair release → stock reconcile → shift reconcile → day-end → backup → reports reconcile).
- SC2 Each scenario records: ID, description, preconditions, role, device, start state, actions, expected UI, API result, DB state, kitchen state, stock movement, chair allocation, financial effect, realtime events, actual, evidence, status.
- SC3 Test layers: domain unit, application, real PostgreSQL integration, API authz, concurrency, WPF ViewModel, WPF interaction, Android component, real MAUI app, device layout, performance, financial invariants, full E2E simulations. Test counts are not evidence.

## AC — Acceptance and reporting (§34, §35)
- AC1 Restaurant functionality, UI/UX, performance, security/reliability and release gates exactly as §34 (see 37 for the gate table). Unverifiable gates are marked BLOCKED or NOT VERIFIED.
- AC2 Release gates: full regression on release commit; release builds; Windows installers generated + verified; signed APK; real Android devices; physical thermal printers; multi-device operation; backup + restore; migrations; owner UAT approval.
- AC3 Final report (§35) with separate Development Ready / UAT Ready / Production Ready verdicts. Compiling code ≠ phase complete.
