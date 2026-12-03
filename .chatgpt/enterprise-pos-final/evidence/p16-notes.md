# Phase 16 notes - performance (PF1-PF7, PERF-001), code only

Branch `feature/p16` from 870d982 (Phases 1-11). Nothing was run: no tests, no load runs, no profiler, no EXPLAIN. Every change below is
justified from the code and from the measured baseline in 24, not from a new measurement. No numbers in this file are measured by this phase.

## Commits
| Commit | What |
|---|---|
| 7bbe1ca | PERF-001: invoice number allocated as the last step before the save (see Rulings 1) |
| 3e36755 | slow-query warning log (> 100 ms, SQL text only) + Development-only `Server-Timing` header (PF1/PF3) |
| e2d41ea | API warm-up service after start (EF model, JIT, password hasher, connection pool) (PF3/PF7, finding 24 s4.5) |
| 04fbd70 | index `IX_KitchenOrders_Status_CreatedAt` (PF3); its `AsSplitQuery` on the table map was reverted in the next commit (see Gaps) |
| 6cc9729 | Desktop: virtualized menu grid, tile reuse, one-step list replace, no category rebuild per stock patch (PF4) |
| d749b96 | Desktop: start-up + navigation stopwatch behind a setting (PF1) |
| 27d5ff4 | Android order builder: memoized visible dishes, 60-card pages, `ShouldRender` on the card (PF5) |
| (last)  | Android `GetMenuAsync` revalidates a stale menu with `?version=` (NotModified) instead of a full download (PF5); this notes file |

## IDs now "Coded (untested)"
PERF-001 (mitigation coded; cause still unproven, see Rulings 1 and Re-measurement), PF1 (timing hooks: Server-Timing, slow-query log, Desktop
PERF lines), PF3 (index, slow-query log, warm-up), PF4 (menu grid virtualization, tile reuse), PF5 (menu cache revalidation, no
re-filtering/re-rendering per tap), PF7 (warm-up; load profiles themselves were Phase 2B). PF2 targets: nothing newly claimed.
PF6 (realtime coalescing/versions) belongs to Phase 17 and is not touched here.

## Schema / index changes needing a migration (integrator)
Exactly one, nothing else:
```
CREATE INDEX "IX_KitchenOrders_Status_CreatedAt" ON "KitchenOrders" ("Status", "CreatedAt");
```
It is already in `KitchenConfigurations.cs` (`HasIndex(k => new { k.Status, k.CreatedAt }).HasDatabaseName("IX_KitchenOrders_Status_CreatedAt")`),
so the model snapshot will differ until the migration is generated (suggested name `Phase16_Performance`; no columns, no data change).
Why: the kitchen board without a station filter reads open tickets by status, oldest first; the existing index starts with the station.
No other index was added on purpose (most FK and filter columns already have one; see Rulings 4). Candidates to decide with EXPLAIN in Phase 19/20,
NOT added: plain `Bills("OrderId")` (the partial unique `IX_Bills_OrderId_Live` only serves queries that also filter `Status <> Voided`),
`OrderItems("OrderId","Status")`, partial index on open `Orders`.

## Behaviour / API changes
- No API contract, DTO, hub-event or setting key changed. `Performance:SlowQueryMs` (configuration, default 100, 0 = off) is new and optional.
- Desktop client settings file: optional `"PerformanceTrace": true` (or env `HOTELPOS_PERF_TRACE=1`) turns on `PERF ...` log lines.
- Audit rows for a finalize now get written in the same order and with the same content (BillFinalized, PaymentReceived, BillSettled);
  they are just added to the audit trail after the invoice number is known.
- Android order builder: at most 60 dish cards are built per category or search; a "Show more (N left)" button (`data-testid="menu-show-more"`) adds 60.

## Rulings
1. **Ruling: PERF-001 - allocate the invoice number as late as possible, keep the counter row lock, change nothing about numbering rules** - the lock
   taken by `InvoiceNumberService.NextAsync` is held to the end of the transaction on purpose (gap-free, rollback gives the number back). It used to be
   taken in `BillWorkflow.FinalizeAsync`, then the transaction still ran seller stamp, GST stamp, `SettleAsync` (tickets, chairs, table, bills lookups)
   and the audit/save/read-back. Now `FinalizeAsync` only moves the bill to Finalized (`Bill.FinalizeWithoutNumber`), and `RunAsync` calls
   `AssignPendingInvoiceNumberAsync` after the command's step and immediately before the single `SaveChanges`. The lock therefore covers: settings
   read (outside the lock, before the upsert) + upsert + duplicate check + SaveChanges + the read-back `GetAsync` + audit SaveChanges + commit. It is the
   same row lock, same upsert, same duplicate-skip loop, same `CurrentTransaction` guard, same rollback behaviour, so numbering stays gap-free. Audit entries that quote the
   invoice number are queued (`AuditWithInvoiceNumber`) and added after allocation in call order. `Bill.Finalize(number,...)` is unchanged for existing callers/tests;
   `Bill.AssignInvoiceNumber` refuses a second assignment or a non-finalized bill. Cost if wrong: if the lock was not the (only) cause, throughput does not
   improve; correctness is unchanged. Residual: the read-back and audit save are still inside the lock (they run in the pipeline around the handler); a further
   step would be to commit the number first and build the response after commit (bigger change, needs measurement first).
2. **Ruling: slow-query log through an EF `DbCommandInterceptor`, SQL text only, always on at 100 ms** - the plan said `LogTo`; an interceptor does not log
   parameters (customer data) and also feeds Server-Timing. Cost if wrong: log noise on a very slow PC (raise `Performance:SlowQueryMs`).
3. **Ruling: `Server-Timing` only behind `IsDevelopment()`** - registered in Program.cs inside the existing Development block, so it cannot reach UAT/production.
4. **Ruling: one index only** - the code base already projects the hot read endpoints (menu, active orders, table map totals) and has partial/composite indexes for the
   hot paths; an index without a query plan is the "indiscriminate index" PF3 forbids. Cost if wrong: a slow report/list that Phase 19/20 EXPLAIN finds; add then.
5. **Ruling: menu not cached on the server** - `GET menu` is already a projection with a version short-circuit (`NotModified`); p50 12-25 ms at 200-1000 items
   (24 s3). A server cache would need stock-change invalidation (Phase 11 live stock). Cost if wrong: menu endpoint p95 under a login storm; the clients already cache.
6. **Ruling: API warm-up is in-process EF queries, not HTTP calls** - HTTP warm-up needs a login (rate limiter, audit). The service opens 4 connections, runs
   small read queries on the hot tables and one password hash, never runs in the `Testing` environment (it would hold connections while a test DB is dropped), and only logs on failure.
   It does not JIT the controllers/JSON serializer/SignalR paths. Cost if wrong: first screens still pay part of the 40-190 ms; harmless.
7. **Ruling: Desktop virtualization only on the order-builder menu grid** - the biggest unbounded list (1,000 tiles with images). DataGrids already virtualize rows
   (DesignSystem style) and the kitchen board does; the order/active-order card lists hold tens of items. Cost if wrong: another long list shows up in the Desktop timing pass.
8. **Ruling: tile reuse by `ReferenceEquals(tile.Item, item)`** - the menu cache patches stock by replacing only the changed `MenuEntryDto`, so unchanged tiles and their
   loaded pictures survive a menu/stock update. Cost if wrong: if a patch replaced every dto, nothing is reused (same cost as before).
9. **Ruling: Android card cap of 60 per page ("Show more")** instead of the Blazor `Virtualize` component - the cards are a CSS grid with variable columns, which
   `Virtualize` (fixed row height, single column) does not fit, and there is no JS interop to add safely in code-only mode. Cost if wrong: a waiter must press "Show more" in a category over 60 dishes.
10. **Ruling: no table-map / my-tables / list incremental patching in this phase** - Phase 17 owns the per-page `RefreshCoordinator` and event envelope on both clients
    and edits the same view models; doing incremental list patches here would collide. PF4/PF6 incremental updates for those lists are left to Phase 17/19.
11. **Ruling: Desktop trace lines through Serilog `Log.Information`** (same files as the other desktop logs), not a new sink. Cost if wrong: none.

## Files touched (for merge-conflict planning)
Shared/hot files (additive, one to a few lines each): `HotelPOS.Api/Program.cs` (1 line, Development block), `HotelPOS.Api/Common/ApiServiceRegistration.cs`
(1 `AddHostedService` line after `UncollectedTicketReminderService`), `HotelPOS.Infrastructure/DependencyInjection.cs` (1 singleton line + `AddInterceptors` gets a second argument),
`HotelPOS.Application/Features/Billing/BillWorkflow.cs` (FinalizeAsync/SettleAsync/RunAsync; audit calls wrapped), `Billing/Commands/AddPayment.cs` (audit call wrapped, 2 lines),
`HotelPOS.Domain/Billing/Bill.cs` (Finalize split in two + `AssignInvoiceNumber`), `Configurations/KitchenConfigurations.cs` (index),
`Desktop/App.xaml.cs` (3 lines), `Desktop/Services/Navigation/Navigation.cs` (2 methods wrapped), `Desktop/Services/Configuration/ClientSettings.cs` (1 property),
`Desktop/Modules/Orders/OrderBuilderViewModel.cs` + `OrderBuilderView.xaml` (menu grid; `BuildMenu`, `ShowItems`, `Items`, `MenuTileViewModel.ImageRequested`),
`Client.Shared/Pages/Waiter/OrderBuilderPage.razor`, `Client.Shared/Shared/MenuItemCard.razor`, `Client.Shared/Services/WaiterApi.cs` (`GetMenuAsync`/`InvalidateMenu`).
New files: `Infrastructure/Persistence/Interceptors/QueryTimingInterceptor.cs`, `Api/Common/ServerTimingMiddleware.cs`, `Api/Hosting/ApiWarmUpService.cs`,
`Desktop/Controls/RangeObservableCollection.cs`, `Desktop/Controls/VirtualizingAdaptivePanel.cs`, `Desktop/Services/Diagnostics/PerfTrace.cs`.
Likely conflicts: Phase 18 (payment/bill audit or print hooks in `BillWorkflow`/`AddPayment`; if it adds `_audit.Add` calls that read `bill.InvoiceNumber` inside a finalize step,
wrap them in `AuditWithInvoiceNumber`, otherwise they log a null invoice number); Phase 12 (`Program.cs`, `ApiServiceRegistration.cs`, `DependencyInjection.cs` one-liners);
Phase 17 (`OrderBuilderViewModel`, `OrderBuilderPage.razor` realtime subscriptions near `OnInitializedAsync`; my edits are in `BuildMenu`/`ShowItems`/the items markup/`TogglePinAsync`).

## Existing tests expected to break or need a look (not run)
- Desktop OrderBuilder view-model tests that assert `Items` tile identity/count right after a menu change or that set `SelectedCategory` and count `CollectionChanged` events (now one Reset per refill, and no category rebuild when the list is unchanged).
- ScreenRendering tests of the order builder (the menu grid is now virtualized: with no height constraint all tiles realize, but a render test with a small host window will only build the visible tiles).
- Client.Tests (bunit) of `OrderBuilderPage`/`MenuItemCard`: `ShouldRender` skips re-render when item/image/pin are unchanged (a test that mutates something else on the card and expects a repaint); a test that counts more than 60 `menu-item` cards in one category.
- Client.Tests/Api tests of `WaiterApi.GetMenuAsync` that expect `api/menu` (no query) after `InvalidateMenu()`: it is now `api/menu?version=N` once a menu was held.
- Api/Application tests asserting audit `BillFinalized/BillSettled/PaymentReceived` content or order, or reading `InvoiceNumber` from the audit JSON: values are meant to be identical.
- Any test that builds a `Bill` and calls `Finalize` is unaffected (signature kept); a test calling the new `FinalizeWithoutNumber` has to call `AssignInvoiceNumber`.
- A model-snapshot / pending-migration check will fail until the integrator generates the `IX_KitchenOrders_Status_CreatedAt` migration.

## Re-measurement procedure (Phase 19/20 must run; nothing here is a result)
Environment as 24 s1 (client, API, PostgreSQL 18 on one PC, API in Release with `ASPNETCORE_ENVIRONMENT=Development` so Server-Timing is on, fresh throwaway DB per run). Same command as 24 s7.
1. **Prove or disprove PERF-001 first, before judging the change.** On the pre-change build (870d982) and the post-change build run `large` and `stress` flat out while sampling
   `SELECT pid, wait_event_type, wait_event, state, left(query,80) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'` and `pg_locks` every 200 ms, with
   `pg_stat_statements` enabled. Expected if the diagnosis is right: waiters on the `InvoiceCounters` row lock before; far fewer and shorter after. If the waits are elsewhere, record where and stop treating PERF-001 as fixed.
2. Re-run all six profiles of 24 s2 (small, medium, large, stress, stress think-10 s, stress burst). Compare p50/p95/p99 per step with 24 s3. Targets (engineering goals, not claims): finalize p95 at 30 and 50 clients flat out well below the 2.2 s / 5.2 s baseline and
   throughput above the ~43 bills/s ceiling; think-10 s run unchanged within noise (every step p95 <= 47 ms before); burst-50 cold p95 below the 0.8 s baseline (warm-up); cold probes below 40-190 ms.
   PF2 limits stay: order/bill p95 <= 750 ms, payment <= 1 s, dashboard/table map <= 500 ms.
3. Read the `Server-Timing` header (`total`, `db` ms and query count) of the slowest `finalize` calls; add it to the LoadTest output if not parsed yet (not done here). Collect the `Slow query` warnings from the API log for the top statements,
   then `EXPLAIN (ANALYZE, BUFFERS)` the top 10 by `pg_stat_statements.total_exec_time`; add an index only for a plan that shows a scan on a growing table (candidates in "Schema" above). Also confirm the table-map split query helps
   at 100 tables (compare `tables` p95 and its statement count) and that `IX_KitchenOrders_Status_CreatedAt` is used by the kitchen board query.
4. **Gap-free proof after the change** (must pass before PERF-001 is closed): after a flat-out run, `SELECT count(*), min(n), max(n)` on the numeric part of `Bills.InvoiceNumber` per period has no gaps and no duplicates; also a run that forces rollbacks
   (payment rejected after finalize, concurrency conflict) leaves no hole. Include an Application test for the deferred assignment (finalize + settle in one command, free bill with `GrandTotal == 0`, finalize then failing step).
5. Desktop: set `"PerformanceTrace": true`, cold start and warm start 5 times each, read `PERF main window shown / start-up flow finished` and `PERF navigate <module>` lines (targets PF2: warm start <= 3 s, cold <= 5 s, warm navigation <= 250 ms);
   order builder with a 1,000-item menu: open, switch categories, type a search, apply a stock patch while open; watch UI-thread stalls and memory. Check the virtualized grid by eye at 1024x768@100, 1366x768@125, 1920x1080@200: scrolling, mouse wheel, touch pan, keyboard focus, the "pin" star, sold-out tiles.
6. Android: real device, order builder with 1,000-item menu and a 200-item category: time to first card, per-tap latency (target <= 100 ms feedback), "Show more", search typing, sold-out change by `StockChanged`, app restart (full menu download vs NotModified); memory/DOM node count.
7. Soak/LAN, append path, reports other than the dashboard, SignalR latency remain as listed in 24 s6 and are not covered by this phase.

## Gaps (honest)
- Nothing in this phase is measured or tested; PERF-001's cause is still a hypothesis, and the improvement is a plausible reduction of the lock window, not a proven fix.
- The read-back and audit save still run inside the counter lock (Rulings 1).
- Settings reads (`BoolSettingAsync` etc.) are uncached database reads, several per command; a settings cache needs invalidation on every settings write and was left alone (Phase 12 touches settings/security).
- `GetMyTables` loads all active orders with items and modifiers to compute amounts; it could be a projection, left for the EXPLAIN pass.
- Desktop: table map / active orders / my tables incremental patching and list virtualization beyond the menu grid not done (Rulings 10); no UI-thread stall or memory measurement; no image decode downsizing for the 140 px tile pictures.
- Android: no persistent menu cache across app restarts (in-memory only), no MAUI/Blazor start-up work, no image lazy-decoding changes (cards already use `loading="lazy"`).
- `tools/HotelPOS.LoadTest` does not yet read `Server-Timing`, sample `pg_stat_activity`, or run append/merge/report steps.
- Slow-query and warm-up code paths were not exercised; `VirtualizingAdaptivePanel` is hand-written `IScrollInfo` code that has never rendered.
- Table map (`GetTableMapHandler`): `Include(CurrentOrder).Include(MergedInto).Include(MergedTables).Include(Chairs)` is one joined query that repeats a table once per merged table x chair.
  `AsSplitQuery` is the fix but lives in `Microsoft.EntityFrameworkCore.Relational`, which `HotelPOS.Application` does not reference (the first attempt did not compile and was reverted).
  Options for Phase 19/20 after EXPLAIN/Server-Timing show it matters: reference the Relational package from Application, or load `Chairs` and merged tables with their own tracked queries so EF fixes up the navigations.
