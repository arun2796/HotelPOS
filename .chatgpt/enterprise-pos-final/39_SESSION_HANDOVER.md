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

**Current position (updated 2026-12-02, Phase 4 complete):** Phase 4 is done on this branch: T1 `af0e73b`, T2 `4e34e9b`, T3 `5538be2`, T4 `4ee7f0b`, T5 `e93732e`, T6 `b41eb55` (draft holds), T7 `9e5fb11` (reservation chairs), T8 `a6107fb` (chair history, public table event), T9 `3c2cd83` (floor UI + client buttons) and the gate commit (docs + evidence). Build 0 errors; Domain 661, Application 441, Api 270, Client 319, Desktop 562 (+2 skipped) = 2253 green (evidence/p04-*). Not pushed. **Resume at Phase 5 (`plans/P05_MERGED_TABLES.md`) Task 1.**

**What the next agent must know (Phase 4 state):**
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
