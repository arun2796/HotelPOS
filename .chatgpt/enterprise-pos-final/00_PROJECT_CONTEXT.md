# 00 Project Context — Enterprise Restaurant POS Final

**Read this first in every new session**, then 39 (handover), 32 (state), 31 (checklist), 03 (issues).

## What this effort is
Owner's master prompt of 2026-12-02 (condensed, with all values, in 04_BUSINESS_REQUIREMENTS_MATRIX.md) asks to turn
the existing HotelPOS into a commercially reliable restaurant POS for Windows desktop + Android, through 22 controlled
phases (§30), with evidence-based verification. Planning/audit was done on Opus 5.5; implementation is to be executed
phase by phase (Sonnet 5.5 sessions) from 30_MASTER_IMPLEMENTATION_PLAN.md and the per-phase plan files in `plans/`.

## Repository facts (verified 2026-12-02)
- Repo `arun2796/HotelPOS`, local `C:\a-personal\Project\HotelPOS`, solution `Restaurant_Pos/HotelPOS.sln`.
- Base: `main` = `origin/main` = `6e770eb` (merge of feature/desktop-android-transformation). Work branch:
  `feature/enterprise-restaurant-pos-final`.
- .NET SDK 10.0.300 (global.json, rollForward latestFeature); workload maui-android 10.0.20.
- Projects: `src/HotelPOS.{Domain,Application,Infrastructure,Contracts,Api,Desktop,Client.Shared,Android}`;
  tests `tests/HotelPOS.{Domain,Application,Api,Client,Desktop}.Tests` (+ `tests/Shared`).
- API: 26 MVC controllers (`src/HotelPOS.Api/Controllers`), SignalR hubs in `src/HotelPOS.Api/Hubs`.
- Application features (CQRS): Auth, Billing, Customers, DayEnd, Denominations, Devices, Exports, Finance, Floor,
  Gst, Import, Kitchen, Licensing, Menu, Operations, Orders, PeriodClosing, Print, Reports, Reservations, Security,
  Shifts, Templates, Users.
- 28 EF migrations; latest `20261201065313_Phase36_BillSeatingLabel`.
- CI: `.github/workflows/ci.yml` (written previously, never observed running).
- No `.codegraph/` index — use Grep/Read.

## Previous efforts (history, do not trust completion claims without source check)
- `.chatgpt/audit/` — first full audit (00–26) and master issue register.
- `.chatgpt/implementation/` — remediation + new features tracker.
- `.chatgpt/desktop-android-transformation/` — Web/PWA removal, Phases 1–10; 18 = readiness report, 06 = issue
  register. Open owner decisions carried over: DEC-1 inventory units (system counts 1 per portion), DEC-2 sold-out vs
  tracking-off, collapsible desktop sidebar (owner earlier chose fixed 196 px — new spec asks adaptive 220–240 / 64–72),
  JWT key rotation (`.tokcache.json` still in git history), local-network rule strictness, docs/ops/12 vs import test.
- `Restaurant_Pos/docs/` — architecture, domain, API reference, realtime events, desktop app, conventions/DoD,
  menus/screens/fields, ops runbooks, design references.

## Environment habits (this PC)
- Run test projects one at a time on an idle PC. Application suite ≈ 9 min; the WPF render test has a 3-min limit.
- Build `src/HotelPOS.Desktop` before `tests/HotelPOS.Desktop.Tests`.
- PostgreSQL tests read `HOTELPOS_TEST_POSTGRES` from the Windows *User* environment; in PowerShell:
  `$env:HOTELPOS_TEST_POSTGRES = [Environment]::GetEnvironmentVariable("HOTELPOS_TEST_POSTGRES","User")`.
- If the owner's app/API is running it locks `src/*/bin`: build with `-p:OutDir=<absolute path>`; never kill their processes.
- `python` in Git Bash is the Store stub and hangs — use PowerShell/sed.
- WPF `BG1002 *.baml not found` is a design-time build glitch: retry or delete `src/HotelPOS.Desktop/obj/Debug`, but
  first grep the log for real errors (CS0103/CS5001).
- Layout audit: `HOTELPOS_MARKUP_EXPORT=<dir> dotnet test tests/HotelPOS.Client.Tests --filter LayoutExport`, then
  `node tools/layout-audit/audit.mjs <dir> src/HotelPOS.Client.Shared/wwwroot <out.json>`.
- Owner wants low token use: Sonnet for mechanical work, run only affected test project while working, full suite once
  per phase end, ≤3 screenshots per review, short reports.

## Document map (this folder)
00 context · 01 exec summary · 02 existing-project audit (index of area audits) · 03 master issue register ·
04 requirements · 05 role/permission matrix · 06 module/screen inventory · 07 state transitions · 08 scenario matrix ·
09 table/chair · 10 merged tables · 11 additional order (+ drafts) · 12 drafts/held (points to 11) · 13 waiter ·
14 kitchen/KOT · 15 cashier · 16 billing/GST/payment · 17 cash shift · 18 stock/portion · 19 UI/UX · 20 design system ·
21 desktop shell · 22 Android responsive · 23 device matrix · 24 perf baseline · 25 perf report · 26 realtime/offline ·
27 security · 28 DB/API changelog · 29 reports/printing · 30 master plan · 31 checklist · 32 state · 33 automated tests ·
34 E2E scenarios · 35 UAT checklist · 36 release · 37 final readiness · 38 business decisions · 39 handover ·
`plans/` per-phase executable task plans · `evidence/` logs, screenshots, measurements.
