# 30 Master Implementation Plan

> **For executing sessions (Sonnet 5.5):** work one phase at a time, in order. If the phase has a file in `plans/`,
> execute it task by task (superpowers:executing-plans). If it doesn't, **first** write `plans/PNN_<NAME>.md` with the
> superpowers:writing-plans skill from the brief below + the named audit sections, then execute it. Every task:
> failing test → fix → passing test → commit. After each task update 31 (checklist), 32 (state); at phase end update
> 03 (issue status), 28 (DB/API changes), 33 (test results), 39 (handover) and commit `docs: phase NN complete`.

**Goal:** Make HotelPOS (WPF desktop + Android MAUI Blazor Hybrid + ASP.NET Core API + PostgreSQL) correct, fast and
usable for a busy restaurant, per 04_BUSINESS_REQUIREMENTS_MATRIX.md, with evidence.

**Architecture principle (from the audits):** split the overloaded "table owns one order" model into explicit
concepts — **Chair** (physical seat), **Order** (= one customer group / bill account, has `BillLetter` + active
`OrderChairs`), **TableGroup** (joined tables), **KitchenOrder** (KOT batch, with `PickupKind`), **Bill/Payment**
(attributed to an explicit shift), **StockMovement** ledger. `Table.Status`, `Table.CurrentOrderId`, `Table.GuestCount`,
`MergedIntoTableId`, `TableJoin` become derived/compat fields kept in sync by one writer for older clients.

**Global constraints:** G1–G11 in 04. Decisions: 38 (implement the DEFAULTED value; never invent policy).
Migrations: additive, named `PhaseNN_<What>` continuing from `Phase36_BillSeatingLabel` (next = 37). Test DB:
`HOTELPOS_TEST_POSTGRES`. Baseline (Phase 0): build OK (5 warnings), tests 1917 passed / 0 failed / 2 skipped.

## Phase map

| Phase | Name | Issues (03) | Plan file | Depends on |
|---|---|---|---|---|
| 0 | Baseline build + tests | — | done (evidence/phase0-*) | — |
| 1 | Docs + source audit | — | done (09,11,14,16,17,18,21,22,05,26) | 0 |
| 2 | Issue register + scenario matrix | — | 03 done; 08 to write in 19 (skeleton now) | 1 |
| **2B** | **P0 containment** | FLR-001, ORD-001/002/004/005, DRF-002, RT-001, KIT-001/002, BIL-001, SHF-001, RPT-001, STK-003 | `plans/P02B_P0_CONTAINMENT.md` | 1 |
| 3 | State machines + transition matrix | KIT-004, KIT-009, FLR-013 | `plans/P03_STATE_MACHINES.md` | 2B |
| 4 | Tables, chairs, independent groups | FLR-002/003/004/008/010/011/012/017/018/019/020/022/024/025 | `plans/P04_TABLE_CHAIR.md` | 3 |
| 5 | Merged tables + cross-table orders | FLR-005/006/007/009/014/015/016/021/023, STK-011 | `plans/P05_MERGED_TABLES.md` | 4 |
| 6 | Additional ordering, drafts, held orders | DRF-001/003–007, ORD-003/008–010, RT-002/010, SEC-004 | `plans/P06_ORDERS_DRAFTS.md` | 4 |
| 7 | Waiter workflow | WT1–WT5 gaps | write at phase start | 5, 6 |
| 8 | Kitchen, KOT, pickup, KOT printing | KIT-003/005–008/010, SEC-005, ORD-006/007, PRN-001/002/005, RT-005/008 | write at phase start | 3, 6 |
| 9 | Cashier ordering + billing workspace | BIL-009/010/011/012, PAY-004 | write at phase start | 6, 8 |
| 10 | GST, payment, refund, cash shift | BIL-002–008, PAY-001/002/003/005, SHF-002–008, RPT-006 | write at phase start | 2B |
| 11 | Menu, portions, live stock | STK-001/002/004–010/012 | write at phase start | 6 |
| 12 | Roles, permissions, security | SEC-001/002/003/006/007/008/010/011/012 | write at phase start | 8, 10 |
| 13 | Shared design system | UIX-006/012, AND-008 | write at phase start | — (UI track) |
| 14 | Windows shell + all-screen UI | UIX-001–005/007–011 | write at phase start | 13 |
| 15 | Android phone/tablet responsive | AND-001–007 | write at phase start | 13 |
| 16 | Performance (baseline early!) | PF1–PF7 | write at phase start; **baseline harness task runs right after 2B** | 0 |
| 17 | Realtime sync + crash recovery | RT-003/004/006/007/009, RC1–RC3 | write at phase start | 6, 8 |
| 18 | Reports, printing, reconciliation | RPT-002–005/007–010, PRN-003/004/006–008 | write at phase start | 10 |
| 19 | Scenario matrix + concurrency verification | SC1/SC2 | write at phase start | 4–11 |
| 20 | Full regression, device + perf validation | UX10/UX11, PF2 | write at phase start | all |
| 21 | Release builds, installer, signed APK, migrations | AC2, SEC-013 | write at phase start (owner earlier said no installer/APK builds — ask before building) | 20 |
| 22 | Physical UAT + final readiness | AC1–AC3 | 35, 37 | 21 |

Order of execution: 2B → 16-baseline → 3 → 4 → 5 → 6 → 8 → 7 → 10 → 9 → 11 → 12 → 17 → 18 → 13 → 14 → 15 →
16-optimize → 19 → 20 → 21 → 22. (Correctness first; UI track 13–15 may run in a parallel session only if it does not
touch the same files — it touches XAML/razor/css, business phases touch Domain/Application/Api.)

## Phase briefs (for phases without a plan file yet)

### Phase 7 — Waiter workflow (WT1–WT5)
- Waiter home (Android + desktop waiter mode): sections My groups (by `Order.WaiterId == me`), My tables, Available
  tables, Pending KOTs, Ready to pick up, Bill requested, Held orders (server drafts), Local drafts (Phase 6 store),
  connection status. One query `GET api/waiter/home` returning counts + lists (projection, no Include chains).
- "Continue order" from a group goes straight to the builder with table/bill/chairs fixed (no re-ask).
- Pickup list shows **per-ticket** Ready batches; Confirm acts on one ticket id (Phase 8 rule).
- Bill request per group (Order), never per table; waiter sees "Payment pending"; no pay/refund buttons for waiter role.
- Fast ordering: short-code search (add `MenuItem.ShortCode` if missing — check first), favourites per user (local),
  frequent items (server, last 7 days top 12), sticky cart total, review sheet.
- Tests: Client bUnit for home sections and continue-order; Application for `WaiterHome` query ownership filter.
- Acceptance: scenario rows S-ORD-01..05 in 08 pass on Android emulator viewport 393×852 and desktop.

### Phase 8 — Kitchen, KOT, pickup (14 §d)
- Ticket flow New → Accept(=Preparing) → Ready → Picked; remove `Accepted` from UI (keep enum value). `PickupKind`
  from Phase 3. `ServeOrderCommand` takes `TicketIds` and uses the same `PickupPolicy` as `CompleteKitchenTicket`
  (Waiter owning the order, or Manager; never Admin/Cashier/Kitchen) — KIT-003, SEC-005.
- Handover for takeaway/delivery: `HandoverKitchenTicketCommand`, permission `kitchen.handover` (BD-05).
- Recall with reason + `kitchen.recall` permission, event `KitchenTicketRecalled` to the waiter.
- Amendments: `AmendOrderItemCommand` (cancel / reduce qty / note / modifier) creating `KitchenVoidTicket` +
  `KitchenOrderAmendment` rows; printed as "CANCEL"/"AMEND" slips (ORD-006, PRN-005). Original tickets immutable;
  snapshot `TableLabelAtCreate`, `ChairsLabelAtCreate`, `WaiterNameAtCreate` (KIT-010).
- KDS card fields per KT2; delayed flag (setting `Kitchen.DelayMinutes`=15); uncollected Ready escalation after
  `Kitchen.PickupReminderMinutes`=5 → event to waiter + manager.
- Printing: server `GET api/print/kot/pending` so a restarting kitchen PC prints missed KOTs once (claim with
  `PrintLogs` row, unique per ticket+copy) — PRN-001; copy numbering counts only *Printed* copies — PRN-002.
- Monitoring audiences: Manager + Admin receive created/updated (read-only); Android kitchen board 60 s safety reload.

### Phase 9 — Cashier workspace (16 §b.1, CA1–CA4)
- Desktop `CashierWorkspaceView` three panels (queue | order | payment) with min widths 280 | * | 320 and a stacked
  layout below 1280 logical px; payment column always visible (scroll inside centre only).
- Destinations consolidated: New order (dine-in/takeaway), Active, Held, Pending bills, Partially paid, Closed,
  Refunds, Shift — as tabs/filters of one workspace, not separate nav items.
- Direct orders through the same `CreateOrderCommand` (KOT/stock rules identical). `MenuItem.RequiresPreparation`
  (BIL-009, default true) → Quick Bill skips KOT for no-prep items only (BD-18).
- Stale-amount guard: Pay sends `BillRowVersion`; server 409 "Bill changed — review new total" (CA4).
- PAY-004: `Payment.ReceiptPrintStatus` (NotRequested/Printed/Failed) + "Payment successful — receipt not printed"
  banner with Reprint; reprint never creates invoice/payment.
- Combined billing (BIL-012): `CombineBillsCommand` allowed while all source bills are Requested/unpaid (withdraw them).
- Android: per BD-17 no payments; Android cashier role gets read-only bill queue (if any) — confirm with owner first.

### Phase 10 — GST, payment, refund, cash shift (16 §d, 17 §d)
- Attribution: every payment/refund/movement gets `CashShiftId` of the **signed-in cashier's** open shift on the
  terminal (BD-06/07); no shift → 409 "Open a shift first"; manager `payments.noshift` override audited. Legacy rows
  keep the device-window fallback only for `CashShiftId IS NULL AND PaidAt < cutover`.
- Z-report snapshot `CashShift.ClosingSnapshotJson`; later changes go to `CashShiftRevision`/`CashAdjustment` (SHF-004/007).
- Refund after day-end allowed, posted to refund business day (BD-08); `[Idempotent]` on movements + collections (SHF-006).
- `Bill.ReversePayment` (manager, Finalized only) (BIL-002); split by quantity with exact reconciliation (BIL-004,
  property test: sum(parts.Payable) == original.Payable ± documented round-off); discount rules BD-13 (BIL-005);
  IGST print (BIL-006); `SellerSnapshotJson` + `BillItems.HsnSac` snapshot (BIL-007/RPT-006); invoice period by
  `Business.TimeZoneId` (BIL-008); `PaymentMethods.Verification` (Manual/Gateway) (PAY-003); reconciliation per
  configured method (PAY-005); reopen requires reason (BIL-003).
- Gate test: the 6400 worked example + refund-in-later-shift + refund-after-day-end + payment-during-close.

### Phase 11 — Menu, portions, stock (18 §4)
- `StockDisposition` on cancel item/order: Restock only when ticket New (BD-21); otherwise `Wasted`/`PreparedCancelled`
  ledger row (STK-001/002). `MenuItem.ManuallyUnavailable` separate from count (STK-004, BD-20).
- `OrderStock.ReserveAsync` sorts ids, single `UPDATE … RETURNING`, aggregates all shortages ("Only 2 portions of Idli
  available") (STK-009, ST4); concurrency test 14 parallel last-portion orders (exists — extend).
- Import: `Billing.DefaultTaxId` (STK-006, BD-22), `ResetStock=false` default (STK-007), undo writes compensating
  ledger rows (STK-005), export + round-trip incl. image/subcategory (STK-012), fix docs (STK-010).
- `StockUnitsPerPortion` column default 1, no UI (BD-19).

### Phase 12 — Roles, permissions, security (05, 26 security)
- Server-issued device credential: on first registration server returns `DeviceSecret`; login requires
  `DeviceId + DeviceSecret` for Waiter/Kitchen/Billing device types; disabled device → 401 even when the name changes
  (SEC-001). Licence terminal count by registered device rows.
- Permission check per request from `UserAccessCache` (already exists — use it for permission claims, TTL 30 s, bust on
  role/permission change) and hub group re-evaluation on change (SEC-002). Convert role-name endpoints/audiences to
  permissions (SEC-003); Admin gets permissions by seed, not by role bypass (SEC-007).
- `GET api/orders/{id}/capabilities` and `GET api/bills/{id}/capabilities` returning allowed actions; clients render
  buttons from it (SEC-008, RL6). Approval tokens bound to requester + entity (SEC-006).
- CI: dependency scan all projects (SEC-012). Document LAN cleartext exception + make user-CA trust debug-only (SEC-011).
  SEC-010 key rotation: prepare runbook; **do not rotate without owner approval**.
- Gate: Api.Tests AuthorizationMatrix extended for every new endpoint × role.

### Phase 13 — Design system (20, UX9)
- Single token source: desktop `Themes/Tokens.xaml` and `Client.Shared/wwwroot/css/tokens.css` with identical names
  and values (spacing 4/8/12/16/24, radii, type ramp, semantic state colours for all 12 states with icon + label).
- Status chip component on both clients (`StatusChip` control / `StatusChip.razor`) used everywhere a state shows.
- Focus visuals (UIX-006), reduced motion (AND-008), light/dark parity check.

### Phase 14 — Windows shell + all screens (21)
- MinWidth/MinHeight 960×600 DIP and content that scrolls instead of clipping (UIX-001); payment column pinned.
- Sidebar 232/68 DIP adaptive (BD-23), grouped admin nav (UIX-007), single status location (UIX-003), top bar per
  UX3 with overflow menu (UIX-004), modal overlays (UIX-005), grid standards: right-aligned numeric columns with
  numeric sort, no clipped columns at 1024, standard empty/loading/error template (UIX-008/009/010), shared
  `PageHeader` control (UIX-011).
- Evidence: render tests at 1024×768@100, 1366×768@125, 1920×1080@200 (existing ScreenRenderingTests harness).

### Phase 15 — Android responsive (22)
- Breakpoints: <600 phone (bottom nav), 600–1023 tablet (nav rail 72 px, master-detail), ≥1024 large tablet (rail +
  two-pane builder: menu | cart). Kitchen board columns by width. Fix AND-003 overflow, IME insets (AND-004), rem
  type + allow zoom (AND-005), Back closes sheets (AND-007).
- Evidence: layout-audit tool across the 9 viewports in UX11 + 3 real emulator screenshots.

### Phase 16 — Performance (PF1–PF7)
- **Baseline task (run right after 2B):** extend `tools/HotelPOS.LoadTest` with `--profile small|medium|large|stress`
  (10/5, 30/15, 60/30, 100/50) and menu sizes 200/500/1000 seeded by a `--seed` command; record p50/p95/p99 per step,
  error rate, throughput; add server timing via `Server-Timing` header middleware (Development only) and EF
  `LogTo` slow-query (>100 ms) logging. Desktop: startup + navigation stopwatch logging behind a setting. Write 24.
- Optimise only measured hot spots: projections instead of Includes, `pg_stat_statements` + EXPLAIN for top 10,
  indexes justified by plans, desktop virtualization + incremental updates, Android menu cache + no per-tap reloads.
- Write 25 with before/after numbers; targets PF2.

### Phase 17 — Realtime + recovery (26)
- Per-page `RefreshCoordinator` (single-flight + trailing refresh, 250 ms coalescing) on both clients (RT-003/004).
- Event envelope gets monotonically increasing `Sequence` per restaurant; client detects gaps → full refresh (RT-006).
- Reconnect refreshes every live page incl. builder (RT-007); multicast awaits all handlers (RT-009).
- Recovery tests: server restart mid-append (idempotent), SignalR down/HTTP up polling fallback, Android process kill
  with pending draft.

### Phase 18 — Reports + printing (17 §RPT, 14 §PRN)
- Recognition dates per BD-09; GST by invoice date incl. unpaid invoices (RPT-003); refunds by refund day (RPT-002);
  cancellations incl. takeaway/delivery (RPT-004); outstanding report (RPT-007); day-end windows (RPT-008); AOV on
  parent bills (RPT-009); cut-off aware dates (RPT-010); joined tables counted once (MT3).
- Printing: per-printer queues with circuit breaker (PRN-003), status probe (PRN-004), cash drawer kick ESC p
  (PRN-006), persistent failed jobs + reprint (PRN-007), routing/dedupe (PRN-008).
- Gate: report totals reconcile with `Payments`/`Bills` raw sums in a seeded full-day dataset (property test).

### Phases 19–22
- 19: fill 08 with every §28 scenario, implement each as an Application/Api test or mark manual; full-day simulation
  as one long Application test using the LoadTest seed; concurrency tests (chair race, merge race, last-portion race,
  claim race, double-pay).
- 20: full regression (all 5 projects), UX10/UX11 matrices, PF2 validation, write 33/34.
- 21: Release builds; installer + signed APK **only with owner go-ahead**; migration from 6e770eb DB copy verified
  (backup → migrate → smoke); write 36.
- 22: UAT checklist 35 with the owner on real hardware; 37 with separate Development / UAT / Production verdicts.

## Owner directive 2026-12-03 — code-only mode for Phases 7–18

The owner decided: from Phase 7 on, **write code only, no tests** (no new tests, no test runs per phase). All testing is done once at the
end (Phases 19–20 become the test phases: write the missing tests, run the full five-project suite, fix what breaks, device + screenshot
checks). Consequences, recorded honestly: Phases 7–18 are "code complete, unverified"; regressions in existing tests may appear only at
Phase 19; the issue register marks rows **Coded (untested)**, never Fixed.

Execution: phases run as **parallel agents, one git worktree each** (siblings of the repo, `../HotelPOS-p<N>`, branch `feature/p<N>-…`),
followed by one integration agent that merges them in phase order, creates the EF migrations, builds, and consolidates the docs.
Rules for phase agents: the solution must still **build** (compiling is not testing); **no EF migrations** (entity/config changes are
listed in the phase notes; the integrator generates one migration per phase, named `Phase4x_<Topic>`); **no edits to shared docs**
(03, 07, 28, 31, 32, 33, 39) — each phase writes `evidence/p<N>-notes.md` instead; existing tests may be left broken only if the note
lists them.
