# 39 Session Handover

**Resume procedure (any new session, any model):**
1. Read 00 (context + env habits), this file, 32 (state), 31 (checklist), then the current phase plan in `plans/`.
2. `git -C C:\a-personal\Project\HotelPOS status` and `git log --oneline -5` — confirm branch
   `feature/enterprise-restaurant-pos-final` and that the last commit matches 32.
3. Continue at 32 "Next action". Do not redo ticked checklist items.

**Model split requested by owner:** planning/audit on Opus 5.5 (done 2026-12-02); implementation on Sonnet 5.5,
phase by phase, executing plan files task by task (superpowers:executing-plans). For phases 7–22, first write the
plan file from the brief in 30 (superpowers:writing-plans), then execute.

**Rules that matter most:** decisions only from 38 (add a row rather than invent); additive migrations with the next
`PhaseNN_` number; failing test first; affected test project while working, all five at phase end; never push, merge
to main, build installers/APK, rotate secrets or touch production without the owner's explicit OK.

**Current position (updated 2026-12-02, Phase 6 complete):** Phase 6 is done on this branch: Track A (server) `4860b50`, `038d6b4`, `80982f9`; Track B (clients, drafts) `c838c92`, `4958336`, `cb8c3f1`, `bc1fa16`; merges `4fe7250`, `52c2f88`; client wiring `64185af`; Task 6 `1b8ac13`; fixes `38fa9c6`; then the gate docs commit. **The Phase 6 gate was build + affected tests only; the full five-project suite was NOT run (owner decision)**: build 0 errors; Client 376 and Desktop 617 (+2 skipped) on the merged tree; Domain 693, Application 523 (+44 filtered on the merged tree), Api 279 from the Track A branch (evidence/p06-summary.txt). Not pushed. **Resume at Phase 7 (waiter workflow): read its brief in `30_MASTER_IMPLEMENTATION_PLAN.md`, write `plans/P07_*.md` (superpowers:writing-plans), then execute Task 1.** Phase 5 state below is still valid.

**What the next agent must know (Phase 6 state):**
- Drafts (clients): a draft is addressed by `Contracts.Drafts.DraftKey` (user + kind + table / bill letter / order / local id; `StorageId`). Android keys `hotelpos.draft2.<StorageId>`, desktop `%LocalAppData%\HotelPOS\<profile>\drafts\<StorageId>.json`; old `hotelpos.draft.<n>` / `table-<n>.json` are moved on first read (marked NeedsReview). Sign-out hides drafts, never deletes them. `TableDto.OccupancyStamp` (computed in `TableMapping`, no column) decides whether a new-order draft is stale (asked about, never auto-restored). A pending send keeps key + exact request + kind (Send/Hold); a retry replays it verbatim, "Check status" looks the key up (`GET orders/by-key/{key}`). Android and desktop both edit a held order with ReplaceItems and send it with Submit (never Append).
- Append rules (server, AO3): Draft change items; Submitted..Served append a batch; BillRequested refused `WITHDRAW_BILL_FIRST`; Billed unpaid `INVOICE_FINALIZED`; part paid/Paid/Completed `ORDER_PAID` -> `POST orders/{id}/supplemental` (new order, `ParentOrderId`, "Bill A+" in order labels only); `POST orders/{id}/withdraw-bill` (order's waiter or `billing.operate`). All append 409s carry `AppendConflictDto`; state-dependent 409s are not stored for idempotent replay. Submit's key is optional on the server; both clients send one. Migration `Phase42_SupplementalOrders`; next free number is 43.
- Edit lock: `OrderSteps.LoadForChangeAsync` refuses (409 `ORDER_LOCKED`) when another user holds the lock (5 min); `orders.edit.any` overrides and it is audited. Any new order-changing command must load the order through it. `ConflictRetryBehavior` retries a keyed lost race once.
- Clients show refusals via `Contracts.Presentation.OrderWorkspace` (words, "Already ordered" per KOT, combined estimate); `ApiResult.ErrorData / ErrorDataAs<T>()` keep a refusal's data. The table-details "Add items (new bill)" action is only offered while the party is still here (`ShowAddSupplemental`, same rule as the server).
- Not verified: no device or screenshot check of any new Phase 6 screen; supplemental orders tested for dine-in only (part-paid chair story weak: a party that leaves first leaves the second order seatless); "Bill A+" is not on bills, KOTs or prints; some Track A/B tests were never seen red (list in 33, Phase 6 section); old local drafts migrated only in tests (Phase 21/UAT).
- Test traps: a Client `WebTokenContractTests` rule bans hex literals in `.razor` (use `var(--token)` without a hex fallback); a full Desktop run took 2 m 17 s here, an earlier Track B run hung in `ScreenRenderingTests` once (not reproduced); never kill dotnet processes, re-run the Desktop project alone into its own log.


**What the next agent must know (Phase 5 state):**
- Joined tables are a `TableGroup` (`Domain/Floor/TableGroup.cs`, `TableGroupMember`): a table is in at most one open group (unique index), all join rules live in `TableGroup.Open/Join/Remove/Close`; the Application side is `TableGroups` (find, join, close, snapshot) and `TableMerges.ReleaseCompanionsAsync` (kept name: every settle/cancel/void/depart/move path calls it) closes the group when the primary table is Available. Final rules: `10_MERGED_TABLE_WORKFLOW.md`. `Tables.MergedIntoTableId` and `TableJoins` are still written for older readers; do not read them for new logic, use the group.
- Commands: `JoinTablesToGroupCommand` / `RemoveTableFromGroupCommand` are the only ones that change membership (merge, join, unmerge, unjoin are adapters). Any new command that seats, releases or frees chairs must go through `ChairLifecycle` and `TableOccupancyService.RecomputeAsync` (the primary counts the chairs of its members); a new "table is free again" path must call `TableMerges.ReleaseCompanionsAsync`. Seating locks only the primary; join/remove lock tables in id order.
- Chairs: `ChairLifecycle.ResolveAndOccupyAsync(..., chairRefs)` resolves `ChairIds` and `ChairRefs` across the group, bare `ChairNumbers` mean the order table. Chair events carry each chair's own table code (`QueueChairEventsAsync`). `OrderDetailDto.ChairLabels` ("T01-C1") is the readable form; `ChairNumbers` alone is ambiguous on a group.
- A group has one party order: a second order on a group table is refused (`TABLE_NOT_AVAILABLE` with the party order summary); a member table with its own order gives `TABLE_GROUP_HAS_SEPARATE_ORDER` (combine orders first). `MoveOrder` refuses a party that holds chairs on member tables.
- Combining orders: `ConsolidateOrdersCommand` + `GetConsolidationPreviewQuery` (rules shared in `ConsolidationRules`); the source stays, cancelled, with `ConsolidatedIntoOrderId` and an `OrderConsolidations` row; `MergeOrdersCommand` is a wrapper (410 one release later, BD-27). Permissions: `orders.create` + ownership/`orders.edit.any`; the group override uses `tables.manage` (no new permissions were added).
- `OrderItem.ServingTableId/Code` (MT5), `OrderItem.IsShareLine` (old equal-split lines: never restocked, not in item reports); `SplitOrderMode.EqualShare` answers 400 `USE_BILL_SPLIT`.
- Migrations: `Phase41_TableGroups`, `Phase41_ServingTable`, `Phase41_Consolidations`, `Phase41_ShareLines`; next free name `Phase41_<Topic>` (or `Phase42_` if the owner prefers). Phase 21 must verify `TableGroupBackfill` and `ShareLineBackfill` on a copy of real data (plus Phase 37-40 as noted below).
- Clients: Android `ChairPicker.Companions` (chair blocks per table), `CombineOrdersSheet`, `TableCard` join badge; Desktop chair chips of the group, combine panel (`TableDetailsViewModel.CombineCommand`), tile `JoinBadge`; both reload on `TableGroupChanged`. Open: the Android order builder shows only the primary table chairs; no visual or device check.
- Test traps: the shared demo database (Api tests) means tests that join tables must create their own tables and cancel their orders; `GetTableMap` shows the guests at each table's own chairs, the whole party is on the primary details.

**What the next agent must know (Phase 4 state, still valid):**
- A paid group keeps its chairs (`PaidSeated`) until `POST api/orders/{id}/departed` or the 60 s sweep (`Floor.PaidSeatedReleaseMinutes`, default 15). Tests that pay an order and then expect the table `Available` must call `MarkGroupDepartedCommand` (Application) or POST `/departed` as a manager first (Api); five Application and eight Api tests were changed that way (see 33).
- A dine-in order with no chairs now gets guest-count free chairs (`NOT_ENOUGH_CHAIRS` otherwise); `SeatPartyCommand` (`POST api/tables/{id}/seat`) creates an empty draft group. Its draft has no hold timeout until the first dish (Task 6).
- Seating commands take a row lock on the table first (`IAppDbContext.LockTableAsync`), before the table or order is read; keep that order in any new seating command.
- Draft holds (Task 6): `OrderChairs.HoldExpiresAtUtc` is refreshed by `ChairLifecycle.RefreshDraftHoldAsync` on every draft change; a SeatParty group has no hold until its first dish. Any new command that changes a Draft or its chairs must call it. `DraftHoldExpiryService` and `PaidSeatedReleaseService` run every 60 s.
- Realtime (Task 8): `TableStatusChanged` carries no order identity; read the table (masked) for it. Reservation chairs (Task 7): `ReservationChairRows` keeps `ReservationChairs` in step with every reservation change; the exclusion constraint `EX_ReservationChairs_ChairId_Window` is the guard.
- Error codes `CHAIR_CONFLICT` (data `ChairConflictDto`) and `NOT_ENOUGH_CHAIRS` are 409; `ChairDto.Label` is "T01-C3".
- Migrations: Phase39_ChairLifecycle, Phase40_ReservationChairs (btree_gist exclusion constraint), Phase40_OrderChairsRestrict exist; next free number is 41. `OrderChairs.ChairId` is Restrict and `Chairs.IsActive` is the soft delete (capacity cuts switch seats off, queries list active chairs only: use `c.IsActive` in every new chair query).
- Clients (Task 9): both clients have Mark departed, Release chair (Left) and Mark chairs clean, the seated summary and chair chips; shared rules live in Contracts (`ChairTapRouting`, `TableDto.SummarizeSeating`). Open: desktop keypad Occupy on a chaired table (FLR-002 remainder), hold job for Reserved chairs and multi-table bookings (FLR-018), no visual device check.
- Phase 21 must verify on a copy of a real database: Phase37-40 backfill SQL (they only ran on empty tables) and the `btree_gist` extension (installer prerequisite).
- Test traps: a mixed-load shared demo database (Api tests) means a test that leaves a table seated breaks others that pick "the first Available table"; clean up with `/departed` or cancel.

**How the owner wants to work (set 2026-12-02):** finish ONE plan task, report it briefly, and ask before starting the next. Phase 4 Tasks 6-10 and the gate were run in one go because the caller asked for it explicitly; do not assume that for other phases.

**Practical notes learned in 2B:**
- EF migration: `dotnet ef migrations add PhaseNN_Name --project src/HotelPOS.Infrastructure --startup-project src/HotelPOS.Api --output-dir Persistence/Migrations` from `Restaurant_Pos`, then hand-add any backfill SQL to `Up`. Tests apply real migrations (`MigrateAsync`), so the SQL is syntax-checked on an empty DB.
- New or changed endpoint: `AuthorizationMatrixTests` fails until the one new line is accepted into `tests/HotelPOS.Api.Tests/authorization-matrix.txt` (copy from the `.actual.txt` it writes, after reading the diff).
- Tests that pay a bill must cook/serve the food first (payment no longer closes uncooked tickets).
- `ScreenRenderingTests.AllScreens_RenderWithoutXamlOrBindingErrors` has a 3-minute limit and can time out in a slow full Desktop run; re-run it alone before treating it as a regression.
- A background command that outlives its timeout is moved to the background; wait with a Monitor on the log, do not poll.
- Before starting a plan task read its section in `plans/` and the matching audit entry (file:line) in 09/11/14/16/17/18/21/22/05/26.

**Practical notes learned in Phase 3:**
- Several source files are CRLF while edits made with `perl -0pi` and `\n` produce LF; patterns need `\r?\n`. A multi-line `perl` pattern that "applies" silently when the file is CRLF is the usual cause of an edit that did nothing: always `git diff` afterwards.
- A table's status is no longer written by commands. To change what a table shows, change the *group* (order status, tickets, chairs) and call `TableOccupancyService.RecomputeAsync(table, ct[, keepSeated])` before saving; never set `Table.Status` for an order-driven state. `Table.EnsureCanTakeNewOrder / EnsureCanTakeChairOrder` are the guards.
- A Paid order whose tickets are still cooking is not a group: `KitchenSync.RecomputeAsync` leaves the table alone for it (the party left; the table may be seated again).
- `KitchenSync.Recompute` is now `RecomputeAsync(order, tickets, table, ct[, closeSettledOrder])`.
- `KitchenOrderStatus.Accepted` (2) is only a legacy persisted value: never produced, shown as Preparing, can be Ready/Cancelled/Preparing.
- Foreground `until grep ...` loops are the allowed way to wait for a background test log; a foreground command is moved to the background after 3 minutes and notifies on completion.
- Phase 38 backfill SQL and the Phase 37 one have only run on empty tables: verify both against a copy of a real database in Phase 21.

## 2026-12-03 — code-only mode
Owner directive (see 30 "Owner directive 2026-12-03"): Phases 7–18 are coded without tests by parallel agents in sibling worktrees, then
merged by an integration agent; all testing happens in Phases 19–20. Phases 7–11 started together from commit after 18c5c57.
