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

**Current position:** Phases 0–2B done and committed (Phase 2B gate green: 1943 tests, 0 failed). Branch has 8 commits ahead of main; nothing is pushed. Next: the Phase 16 baseline task (performance harness), then Phase 3 Task 1.

**How the owner wants to work (set 2026-12-02):** finish ONE plan task, report it briefly, and ask before starting the next. Do not run several tasks in a row.

**Practical notes learned in 2B:**
- EF migration: `dotnet ef migrations add PhaseNN_Name --project src/HotelPOS.Infrastructure --startup-project src/HotelPOS.Api --output-dir Persistence/Migrations` from `Restaurant_Pos`, then hand-add any backfill SQL to `Up`. Tests apply real migrations (`MigrateAsync`), so the SQL is syntax-checked on an empty DB.
- New or changed endpoint: `AuthorizationMatrixTests` fails until the one new line is accepted into `tests/HotelPOS.Api.Tests/authorization-matrix.txt` (copy from the `.actual.txt` it writes, after reading the diff).
- Tests that pay a bill must cook/serve the food first (payment no longer closes uncooked tickets).
- `ScreenRenderingTests.AllScreens_RenderWithoutXamlOrBindingErrors` has a 3-minute limit and can time out in a slow full Desktop run; re-run it alone before treating it as a regression.
- A background command that outlives its timeout is moved to the background; wait with a Monitor on the log, do not poll.
- Before starting a plan task read its section in `plans/` and the matching audit entry (file:line) in 09/11/14/16/17/18/21/22/05/26.
