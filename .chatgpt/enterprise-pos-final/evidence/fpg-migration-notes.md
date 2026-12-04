# FPG real-data migration trial (2026-12-04)

Branch `fpg/migration` (worktree `HotelPOS-fpg-migration`), code head 751edf8, newest migration `Phase49_CodeGaps`.
Owner approved: scratch COPY of the local dev database, migrations applied to the copy only. `hotelpos_dev` was only read (`pg_dump`); no `hotelpos` database exists on this server and none was touched. Credentials were read from the user environment variable inside each command and appear in no file or log (the apply log is redacted and grepped).

## 1. Source inventory (`hotelpos_dev`, counts only, no personal data)
- `__EFMigrationsHistory`: 23 rows, newest `20261124184559_Phase31_SeatGroupTickets`. So **19 migrations were pending**: Phase32 .. Phase49 (Phase32, 33, 34, 35, 36, 37, 38, 39, 40 x2, 41 x4, 42, 43, 47, 48, 49). The dev DB pre-dates the chair tables (Phase34), so this trial also covers Phases 32-36, not only 37-49.
- Rows: Orders 3 (1 BillRequested, 2 Completed; all takeaway), OrderItems 4, Bills 3 (2 settled/finalized, 1 open), BillItems 4, Payments 2 (one method, both Active), KitchenOrders 3 (2 completed, 1 new), KitchenOrderItems 4, Tables 4, Reservations 0, StockMovements 0, CashShifts 1 (open), CashMovements 0, BusinessDayCloses 0, InvoiceCounters 1, MenuItems 19, Categories 5, PreparationStations 3, Users 1, Devices 1, PrintLogs 2, AuditLogs 29.
- Consequence: the real rows exercise Phase37/38 (completed tickets), Phase34 (4 tables -> 20 chairs), Phase43 (open ticket header, HSN lookup) and Phase49 defaults. They contain **no** dine-in order, merged table, reservation, closed shift, share line or append key, so a second, synthetic trial (section 5) covers those backfills.

## 2. Procedure and evidence
1. `pg_dump -Fc hotelpos_dev` -> `C:\a-personal\db-backups\hotelpos_dev-pretrial-20261204-160341.dump` (162,721 bytes; kept).
2. `hotelpos_migtrial_20261204160341` created and restored from the dump (history = 23 rows again).
3. BEFORE facts (`fpg-migration-sql/facts.sql`, output `facts_real_before.txt`): bills by day/status/payment status with subtotal, discount, tax, round-off, grand total, paid, refunded; payments by day/method/status with amount, tendered, change, refund rows; InvoiceCounters and invoice numbers (count, distinct, duplicates, min/max); status counts of orders/tickets/shifts/tables; shift variance; bill line totals.
4. `dotnet ef database update --no-build --project src/HotelPOS.Infrastructure --startup-project src/HotelPOS.Api --connection <copy>` from `Restaurant_Pos` (the EF code path; the API's `DatabaseInitializer` calls `MigrateAsync`, the same migrations). Full verbose log, redacted: `fpg-migration-apply.log`.
   - Result: exit 0, **19 migrations applied, 16 s wall clock including process start; SQL time per migration 2-563 ms** (slowest: Phase40_ReservationChairs with `CREATE EXTENSION btree_gist` + the exclusion constraint). 42/42 rows in history.
5. AFTER checks: section 3.

## 3. Money and invoice integrity (copy of real data)
`diff facts_before facts_after` = **identical** (also identical after the API had started and the seeder had run). Totals: 2 settled bills grand total 840.00 paid 840.00 (tendered 900.00, change 60.00), 1 open bill 231.00, tax 40.00 + 11.00, refunds 0, 2 payments 840.00. Invoice counter `2026 -> 2`, invoices `INV-202611-000001..000002`, 0 duplicates, 0 gaps. Bill line total 1071.00 over 4 lines. Shift 1 still open, no change.
The reports API returned the same figure afterwards (`/api/reports/sales/daily`: 2 bills, 840.00).

## 4. Backfill checks on the real copy (`fpg-migration-sql/checks.sql`, 34 checks, 34 PASS)
Each row is `expected` (computed independently from the source tables) against `actual`. Many are legitimately 0 = 0 because the real data has no such rows (see section 1); those are marked "vacuous" below.

| Check | Expected | Actual | Result |
|---|---|---|---|
| History 42 rows, newest Phase49 | 42 | 42 | PASS |
| No unvalidated constraint, no invalid index | 0 | 0 | PASS |
| P37 OrderBatchKeys = orders with LastAppendKey (vacuous: none) | 0 | 0 | PASS |
| P38 completed tickets all got PickupKind, matching the completing user's role (2 tickets, Admin -> 3); open ticket stays NULL | 2 / 0 | 2 / 0 | PASS |
| P34 chairs = sum(max(capacity,1)) | 20 | 20 | PASS |
| P39 chairs active; no seated/occupied chair without an active OrderChair; CK_Chairs_Status allows 6, CK_Tables_Status allows 8 | 20, 0, ok | 20, 0, ok | PASS |
| P40 OrderChairs.ChairId FK is RESTRICT; btree_gist present; exclusion constraint present; ReservationChairs = reservations (vacuous) | r,1,1,0 | r,1,1,0 | PASS |
| P41 TableGroups, share lines, TableGroupId/ParentOrderId (vacuous) | 0 | 0 | PASS |
| P43 open ticket waiter label = display name (1 row); table label (vacuous, takeaway); closed tickets keep NULL | 1 / 0 / 0 | 1 / 0 / 0 | PASS |
| P43 BillItems HSN (vacuous: menu has no HSN), CashAdjustments (vacuous: only shift is open), ManuallyUnavailable (vacuous), no snapshot backfill | 0 | 0 | PASS |
| P47 both indexes exist; FinalizedAt backfill deliberately NOT done (bills with SettledAt and no FinalizedAt unchanged) | 2 / 0 | 2 / 0 | PASS |
| P48 Devices secret columns NULL (1 device) | 1 | 1 | PASS |
| P49 Payments.VerificationStatus 0 and ExternalTxnId NULL (2), ItemDiscountApprovedBy NULL (4), Categories.ParentId NULL (5) + FK + index, PickupReminderMinutes NULL (3) | all | all | PASS |
| P35/36 seating label only for dine-in with table code (vacuous) | 0 | 0 | PASS |

App start against the copy (Development config, env connection string, DemoData off): `/health` = Healthy (database Healthy, disk Healthy), `/api/system/info` OK (apiVersion 0.2.1). Admin sign-in with the dev user succeeded; authed GET `orders/active`, `billing/pending`, `billing/closed`, `reports/dashboard`, `reports/sales/daily`, `tables`, `reservations`, `shifts/current` all HTTP 200 with the expected rows (`/api/kitchen/board` was a wrong route in my probe, 404, not a defect). Log: 0 error lines; the seeder ran against the migrated DB (RolePermissions 108, Settings 59) without touching money.

## 5. Synthetic legacy trial (second scratch copy, `..._seeded`)
Because the real rows do not contain the shapes the backfills target, a second copy was restored from the same dump and legacy-shaped rows were inserted at the Phase31 schema (`seed0.sql`): 2 merged companion tables, 4 dine-in orders (one with LastAppendKey on an active order and on a completed order, one on a companion table), items with seat codes A, B, 01A, C and an "Equal Share 1/2 (Order #2001)" line, a waiter-completed ticket and an open ticket, a bill for a dine-in table, HSN on the menu, three manually-off dishes (one sold out), shifts closed with -50 variance / handed over 0 / force-closed +20 with no reason / closed with NULL variance. Migrated to Phase39, then reservations with ChairNumbersCsv (`seed1.sql`: double booking, empty CSV, cancelled overlap, non-existent chair, CSV with spaces) and two TableJoins rows were added (Phase34 creates those columns/tables), then migrated to Phase49 (11 s). Money/invoice facts identical before and after. **21 hand-derived checks (`checks_seeded.sql`): 21 PASS**:
- P37 OrderBatchKeys 101:2 and 103:1 (key + max item batch); P38 PickupKind waiter-completed 1, admin-completed 3, open NULL.
- P34/39 20 chairs (capacity floor 1), seat letters mapped to the right chair per table, OrderChairs active only for non-final orders, chair status Seated(2)/Occupied(3) per order status.
- P35/36 BillLetter A/A/C; bill seating snapshot `Table T4 - Bill A - Chairs 1`.
- P40 ReservationChairs exactly as designed (earlier reservation keeps a double-booked chair, empty CSV = all free active chairs, cancelled overlap allowed, missing chair gives no row, spaces in CSV parsed); status mirrors the reservation; the exclusion constraint rejects an overlapping Booked chair (tested in a rolled-back transaction).
- P41 one group (primary T1, members T1/T2/T3), PrimaryOrderId = the single active order, group opened at the earliest TableJoins time, stale join (primary without companions) deactivated, live join kept, UnresolvedSql empty; share line flags only the named line.
- P43 open-ticket labels, HSN 4/4, CashAdjustments exactly -50 (reason kept, approver kept) and +20 (ForcedReason) and none for 0/NULL variance, ManuallyUnavailable = items 1 and 3 only.
- `FinalizedAt` not backfilled.
Three checks failed on my first run (my regex for the check-constraint text, and two expected strings in the wrong sort order); the migrations were right; the checks were corrected and re-run green. Two generic checks (`ReservationChairs rows = reservations`, `TableGroupId all NULL`) are only meaningful on the real copy and are expected to differ on the seeded copy.

## 6. Rollback and backup
- Restore proof: the pretrial dump restored with `pg_restore --exit-on-error` into a third scratch DB; its facts are identical to BEFORE and row counts match (Orders 3, Bills 3, Payments 2, KitchenOrders 3, Tables 4, CashShifts 1, MenuItems 19, AuditLogs 29).
- Down path (on the seeded copy): `database update Phase31_SeatGroupTickets` reverted all 19 migrations cleanly; money/invoice facts identical; re-applying Up worked (19). Reverting past Phase34 drops `Reservations.ChairNumbersCsv` and TableJoins, so the reservation chair list and the join history are lost on a rollback (documented design: Down drops columns; restore the dump instead).
- All three scratch databases (`hotelpos_migtrial_20261204160341`, `..._seeded`, `..._restorecheck`) were dropped after verifying the names; `hotelpos_dev` unchanged (23 history rows, 3 orders). The `.dump` file is kept.

## 7. Issues and rulings
- No migration or backfill defect found; no code change was needed.
- Side effect, cleaned: the API instance I started for the health check read `appsettings.Development.json`, so it listened on port 5000 (not my env port) and its hourly scheduled backup wrote `hotelpos-20261204-160951.dump` (of the scratch copy) into `C:\ProgramData\HotelPOS\Backups`. I stopped that process (verified it was mine by start time) and deleted exactly that one file. Other files in that folder were not touched (28 remain). Lesson for the next trial: check `appsettings.Development.json` (Kestrel URL, scheduled backup folder) and override both through environment variables before starting the API against a scratch DB.
- Ruling: `Bills.FinalizedAt` backfill from `SettledAt` stays omitted. On the real copy the two settled bills already have FinalizedAt set, so there was no row for it; nothing in the trial justifies writing a settle time into an invoice-time column.
- Observation (no change): the Phase40 reservation backfill casts `ChairNumbersCsv` with `::int[]`; a hand-edited non-numeric CSV would abort the whole migration. The app only writes numeric CSVs, and the dev data has no reservations, so it was left as is. If a real client DB may have hand-edited rows, pre-check with `SELECT 1 FROM "Reservations" WHERE "ChairNumbersCsv" ~ '[^0-9, ]'` before the upgrade.
- Reminder from 39: `Cash.AttributionCutoverUtc` must equal the deploy time on a real client DB; the dev copy's seeded value is whatever the dev DB had.

## 8. Not covered
- Real client data (the dev DB has 3 orders; shapes in section 5 are synthetic and hand-picked).
- Volume: no large tables, so timings (2-563 ms per migration) say nothing about a year of orders; the backfills are set-based except the Phase40 PL/pgSQL loop, which is row-by-row per reservation x chair.
- Upgrade of an installed Windows service through the installer path, `BackupBeforeMigrate`, and the clean-VM test (docs/ops).
- Android/WPF clients against the migrated DB; SignalR; printing; Phase 21 items needing owner go-ahead.
