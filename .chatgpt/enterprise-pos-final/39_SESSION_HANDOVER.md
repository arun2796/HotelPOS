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

**Current position (updated 2026-12-02, Phase 4 Tasks 1-5):** Phase 4 Tasks 1-5 done on this branch (T1 `af0e73b` schema + settings, T2 `4e34e9b` paid != departed, T3 `5538be2` seating concurrency, T4 `4ee7f0b` chairs mandatory + SeatParty, T5 the commit after them: change/move chairs; hashes also in 31). Build 0 errors; Domain 658, Application 423, Api 270, Client 308, Desktop 553 (+2 skipped) all green (evidence/p04-t5-*). Not pushed. **Resume at Phase 4 Task 6 (draft holds expire)**, then 7, 8, 9, 10 (gate) in `plans/P04_TABLE_CHAIR.md`.

**What the next agent must know (Phase 4 state):**
- A paid group keeps its chairs (`PaidSeated`) until `POST api/orders/{id}/departed` or the 60 s sweep (`Floor.PaidSeatedReleaseMinutes`, default 15). Tests that pay an order and then expect the table `Available` must call `MarkGroupDepartedCommand` (Application) or POST `/departed` as a manager first (Api); five Application and eight Api tests were changed that way (see 33).
- A dine-in order with no chairs now gets guest-count free chairs (`NOT_ENOUGH_CHAIRS` otherwise); `SeatPartyCommand` (`POST api/tables/{id}/seat`) creates an empty draft group. **Task 6:** do not let the draft-hold expiry cancel a SeatParty group (a seated walk-in has not ordered yet): see the ruling in 32.
- Seating commands take a row lock on the table first (`IAppDbContext.LockTableAsync`), before the table or order is read; keep that order in any new seating command.
- Error codes `CHAIR_CONFLICT` (data `ChairConflictDto`) and `NOT_ENOUGH_CHAIRS` are 409; `ChairDto.Label` is "T01-C3".
- Migrations: next free number is 40 (Phase39_ChairLifecycle exists). `OrderChairs.ChairId` FK is still Cascade and `Chairs.IsActive` is unused: both belong to Task 8 (soft delete), see the ruling in 32.
- Open in Phase 4 from this part: table-level `OccupyTable` still seats without chairs (FLR-002 part-fixed); no client calls `/chairs/change` or `/departed` yet (no Android "Release chair" / "Mark departed" buttons, no desktop buttons): Task 9 UI must add them; Android picker already shows PaidSeated as occupied; Desktop shows chair tiles only on a new order.
- Test traps: a mixed-load shared demo database (Api tests) means a test that leaves a table seated breaks others that pick "the first Available table"; clean up with `/departed` or cancel.

**How the owner wants to work (set 2026-12-02):** finish ONE plan task, report it briefly, and ask before starting the next. Do not run several tasks in a row.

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
