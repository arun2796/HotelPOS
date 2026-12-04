# 25 Performance Results (Phase 20, PF2 validation, PERF-001; final 0.3.0 re-measurement and soak in section 8)

Measured 2026-12-03 on `feature/enterprise-restaurant-pos-final` (head 64db00f + the one code change below), same harness and machine as 24
(`tools/HotelPOS.LoadTest`, i5-1235U 12 logical cores / 15.7 GB, client + API + PostgreSQL 18.6 on one PC, API Release with
`ASPNETCORE_ENVIRONMENT=Development`, a fresh throwaway `hotelpos_perf_p20_*` database per run, 3 minutes of load, backups off).
Raw results: `evidence/perf/p20-*` (`.json` machine-readable, `.txt` console output UTF-16, `-pgsamples.txt` 250 ms `pg_stat_activity` / `pg_locks`
samples of the four flat-out runs, `-apiproc.csv` API CPU seconds / working set, `-api.log` scratch and git-ignored). Baseline: 24 and `evidence/perf/baseline-*`.

## 1. PERF-001 verdict (proved, then reduced)

**Cause, proved.** Flat out at 30 clients on the current code (Phase 16 reorder in), `pg_stat_activity` sampled every 250 ms:
every single `Lock` wait of the whole run (5,427 backend-samples, 100 %) is the statement `INSERT INTO "InvoiceCounters" ... ON CONFLICT ... DO UPDATE`
(wait event `Lock:transactionid`, i.e. a row-lock wait on the counter row held by another finalising transaction); 4.6 backends on average were
blocked at any moment (max 21 of 30). The API's own slow-query log agrees: 1,814 of the 1,905 statements over 100 ms are that upsert (mean 754 ms).
Server-Timing `finalize` p95 1,335 ms of which database 1,308 ms. `EXPLAIN (ANALYZE, BUFFERS)` of the upsert and of the duplicate check: PK
insert-on-conflict (8 ms cold) and an index-only scan on `IX_Bills_InvoiceNumber` (0.1 ms): the plans are fine, the time is waiting for the lock, not running.
`evidence/perf/p20-explain-invoice-upsert.txt`. (`pg_stat_statements` is not loaded on this PostgreSQL; enabling it needs a server restart and a config change, so it was not touched.)

**Phase 16 alone did not fix it.** Run on the Phase 16 code at 50 clients: finalize p95 **4.54 s** (baseline 5.25 s), 12.1 blocked backends on average.
Why: an EF command trace of one finalize showed the transaction still ran about 13 statements after the counter upsert (duplicate check, the bills/orders UPDATE,
then the 8-query read-back of the bill, the audit insert, COMMIT), so the lock was held for roughly 30 ms per bill and bills queued behind each other
(1 / 30 ms is the 33 bills/s ceiling seen).

**Code change (one file, `BillWorkflow.RunAsync`).** The bill is saved without a number, read back, and only then the number is allocated, written
(second `SaveChanges`) and put into the response (`InvoiceNumber` and the new `RowVersion`; the xmin row version changes with the second save, the 17 test
failures of the first attempt were exactly `CONCURRENCY_CONFLICT` on the stale version). Lock window is now: upsert, duplicate check, UPDATE, audit insert, COMMIT.
Same row lock, same upsert, same duplicate-skip loop, same transaction guard, so numbering stays gap-free; audit entries still carry the number (they were
already queued until the number is known). Tests: Application tests filtered to Bill/Invoice/Payment/Concurrent/Finalize/Report/Print/DayEnd/MoneyScenario/ShiftTests **169 passed, 0 failed**;
Api tests **316 passed, 0 failed** (includes `Finalize_GivesGapFreeInvoiceNumbers_UnderParallelFinalisations`, `AFailureAfterThePaymentInsert_RollsBackBillOrderTableAndInvoiceNumber`,
`ParallelFirstPayments_GiveGapFreeInvoiceNumbers_EvenWhenOthersFailAfterTheFinalizeStep`).

**Measured effect (flat out, same harness; "before" = Phase 16 code, "after" = this change):**

| Run | finalize p50 / p95 / p99 / max (ms) | blocked backends (avg) | InvoiceCounters slow queries | bills/s |
|---|---|---|---|---|
| Baseline 30 clients (2026-12-02, Phase 2B code) | 63 / 2,217 / 4,849 / 13,417 | not sampled | not logged | 42.9 |
| 30 clients before (Phase 16 code, 2026-12-03) | 95 / 1,350 / 2,325 / 4,659 | 4.6 | 1,814 | 32.9 |
| **30 clients after** | 117 / **199** / 399 / 1,262 | **0.3** | 149 | 29.2 |
| Baseline 50 clients | 67 / 5,246 / 10,293 / 25,147 | not sampled | not logged | 41.4 |
| 50 clients before (Phase 16 code, same session as after) | 120 / 4,541 / 7,155 / 13,989 | 12.1 | 2,037 | 28.8 |
| **50 clients after** | 225 / **1,084** / 1,802 / 4,075 | **2.3** | 1,440 | 27.4 |

Verdict: **the cause is the counter row lock (proved); the finalize queue is reduced by about 85 % at 30 clients and 76 % at 50 (p95 4.5 s to 1.1 s, same-session A/B),
but PERF-001 is not closed.** At 50 clients flat out finalize p95 is still 1.08 s (over the 750 ms limit) and some blocking remains (2.3 backends). Throughput did **not** rise
(27-29 bills/s against 29-33 before the change, 41-43 in the baseline): after the change every step runs at a similar ~2x slower speed than in the baseline because the API is now
CPU-bound (API process about 3.7 cores of 12 on average, working set 450-465 MB; the load generator and PostgreSQL share the PC), so the ceiling moved from the lock to the CPU.
The "throughput above 43 bills/s" goal is **not met**; why the whole server does about 20 % fewer calls/s than on 2026-12-02 (more work per call from Phases 7-18, the extra
"group left" call, or machine state) was not separated and is open.

Gap-free and money proof (all eight databases, run before they were dropped; `p20-gapfree-sql.txt`): in every run `Bills` with an invoice number = settled bills = counter
`LastNumber`, numeric tail runs 1..N with **0 gaps, 0 duplicates** (30/50-client flat out: 6,014 / 5,350 / 5,274 / 5,012 invoices), and `Bills.GrandTotal` equals the sum of its `Payments` for every
settled bill (0 mismatches). For the 50-client "after" database the Day End precheck summary and the daily-sales and payments reports (API, admin) were read back:
5,012 bills, gross sales 1,768,450.00 = SQL sum of bills = SQL sum of payments = Cash 5,012 payments 1,768,450.00, refunds 0 (`p20-recon-stress-fix-*.json`). Rollback-gap behaviour rests on the existing
tests above (no forced-rollback load run was made). Side observation, not new: invoice numbers are not in `FinalizedAt` order under contention (1,625 of 5,012 consecutive bills at 50 clients flat out, 111 of 3,919 at 5 clients, and 1,765 of 5,274 before the change)
because `FinalizedAt` is stamped before the wait for the counter lock; numbers themselves are gap-free and unique. If the venue's GST view wants dates non-decreasing with numbers, stamp the finalize time after the number is taken (not done).

## 2. All profiles next to the baseline (p50 / p95 / p99 ms; 0 errors in every run, every bill-requested event delivered)

| Step | small 5: base | small 5: now | medium 15: base | medium 15: now | large 30: base | large 30: now | stress 50: base | stress 50: now |
|---|---|---|---|---|---|---|---|---|
| table map | 12/17/24 | 13/17/21 | 25/35/47 | 32/55/85 | 35/47/76 | 78/129/187 | 40/57/105 | 142/256/468 |
| submit order | 29/42/59 | 41/50/60 | 51/64/84 | 84/121/164 | 53/68/92 | 152/212/295 | 55/71/122 | 235/355/1,045 |
| kitchen start | 14/20/29 | 18/22/26 | 26/35/50 | 39/61/92 | 27/37/57 | 83/125/190 | 28/39/85 | 139/227/437 |
| request bill | 25/37/54 | 29/36/45 | 45/59/78 | 60/90/133 | 48/63/89 | 117/172/273 | 49/65/116 | 185/300/985 |
| **finalize** | 23/35/54 | 24/31/38 | 55/104/209 | 54/84/123 | 63/2,217/4,849 | 117/**199**/399 | 67/5,246/10,293 | 225/**1,084**/1,802 |
| payment | 31/45/64 | 31/39/49 | 55/70/90 | 65/96/143 | 58/73/97 | 124/179/245 | 60/76/111 | 194/298/420 |
| group left (new harness step) | n/a | 25/31/37 | n/a | 52/77/112 | n/a | 98/145/209 | n/a | 157/251/374 |
| Cycles in 3 min / bills per s | 5,066 / 28 | 3,919 / 21 | 8,062 / 44 | 5,327 / 29 | 7,842 / 43 | 5,350 / 29 | 7,582 / 41 | 5,012 / 27 |

"now" = after the code change. Flat out the 15-, 30- and 50-client runs are CPU-bound now; the machine is a 12-thread laptop CPU with sustained all-core load (run-to-run drift of about 10-15 % was seen
between the two 30-client runs 25 minutes apart, so differences under that size are noise).

Realistic pace (stress 50 devices, 100 tables, 1,000 items, 10 s think), nothing queues, 0 lock waits, 1 slow query:

| Step | baseline p50 / p95 / p99 | now p50 / p95 / p99 |
|---|---|---|
| table map | 20/30/44 | 19/30/43 |
| submit order | 29/47/55 | 32/**52**/66 |
| kitchen start / ready | 12/19/22 | 13/19/27 |
| request bill | 21/32/37 | 20/31/73 |
| finalize | 18/29/46 | 17/26/49 |
| payment | 24/36/49 | 22/31/68 |
| serve | 13/20/24 | 15/21/40 |
| Cycles (3 min) / bills per s | 900 / 5 | 897 / 5 |

Unchanged within noise (submit order p95 52 against 47 ms is the only step above the baseline's 47 ms ceiling and is far inside the 750 ms limit). API CPU at this pace: about 0.1 core, total machine CPU about 6 %.

Burst (50 clients, first cycle all at once on a freshly started API; tool option `--no-stagger` added now, the baseline burst used an earlier, unstaggered tool state, so this is an approximation of that protocol):

| | baseline p95 | now p95 |
|---|---|---|
| submit order | 762 | 951 |
| request bill | 819 | 1,048 |
| finalize | 531 | 306 |
| kitchen start | 240 | 177 |
| table map | 197 | 145 |

Target "burst-50 cold p95 below the 0.8 s baseline" is **not met** (submit order 0.95 s, request bill 1.05 s): the warm-up service added in Phase 16 did not measurably reduce the first-cycle cost.

Cold / warm probes (first call after API start, then 20 warm calls; p50 ms): sign in cold 80-85 (baseline 72-77), menu 99-121 cold (104-125), table map 148-199 cold (120-183), active orders 41-50 (40-150),
kitchen board 117-123 (88-186), dashboard 90-126 (92-158); warm p50 within 1-3 ms of the baseline for every screen (menu 9-24 against 12-25 ms). The target "cold probes below 40-190 ms" is met only in the sense that
they are still in that band; **no improvement from the warm-up is measurable**.

## 3. PF2 targets (server side, loopback, realistic pace; LAN and device time excluded)

| Target (p95) | Result | Verdict |
|---|---|---|
| Dashboard and table-map refresh <= 500 ms | table map 30 ms, dashboard warm 8-12 ms; flat out at 50 clients 256 ms | met |
| Order submission <= 750 ms | 52 ms realistic; 355 ms flat out at 50 | met |
| Bill generation <= 750 ms | request bill 31 ms, finalize 26 ms realistic; flat out 30 clients 172/199 ms; **flat out 50 clients 300 / 1,084 ms** | met at realistic pace and at 30 clients; **not met at 50 flat out (finalize 1.08 s)** |
| Payment <= 1 s | 31 ms realistic, 298 ms flat out at 50 | met |
| Common report <= 2 s | dashboard 8-12 ms; daily sales and payments report each answered within a single call after 5,012 bills (not timed); other reports not measured | partly measured |
| Throughput above the 43 bills/s ceiling of the baseline | 27-29 bills/s flat out, CPU-bound | **not met** |
| Burst cold p95 below 0.8 s | 0.95 s | **not met** |
| Additional-order submission, kitchen event latency, client-side targets, start-up | not measured | not measured |

## 4. What was not measured

Desktop (UI thread stalls, start-up, navigation, the virtualized menu grid), Android (device, WebView, menu revalidation), the real restaurant LAN and a separate server PC, soak / multi-hour runs,
SignalR commit-to-delivery latency, reconnect storms, append / merge / refund / held-order / PDF / Excel / print paths under load, reports other than dashboard (timed) and daily-sales / payments (correctness only),
a forced-rollback load run, `pg_stat_statements` ranking (not enabled), PostgreSQL's own CPU, connection-pool use, and any run on the pre-Phase-7 build to explain the ~20 % lower flat-out call rate.
Differences below about 15 % between runs on different days are inside the noise of this laptop.

## 5. Harness and tool changes made for this phase (not product code)

- `Program.cs`: after the payment each client taps "group left" (`POST orders/{id}/departed`). Phase 4's paid-seated rule keeps the table and chairs busy for 15 minutes after payment, so without this the first run
  stopped after 60 cycles with every client waiting for a free table (that run was discarded; it measured the harness, not the server). The step shows in the table as `group left` and adds one call to every cycle, so cycle counts are not comparable one-to-one with 24.
- `--no-stagger` (burst mode), `run-profile.ps1`: `-Clients`, `-KeepDatabase` (so the SQL gap-free proof can run before the database is dropped), `-NoStagger`.
- Sampling scripts (`pg_stat_activity` / `pg_locks` through `psql \watch`, API process CPU) lived in the session scratch folder; the samples themselves are in `evidence/perf/*-pgsamples.txt` and `*-apiproc.csv`.

## 6. Re-running

```powershell
cd Restaurant_Pos
.\tools\HotelPOS.LoadTest\run-profile.ps1 -Profile stress -Minutes 3 -MenuItems 1000 -Label p20-stress-m1000-fix -KeepDatabase `
    -Machine "i5-1235U 12c 16GB" -OutDir ..\.chatgpt\enterprise-pos-final\evidence\perf   # then psql the kept hotelpos_perf_* database, then drop it
```

## 7. Reconciliation 2026-12-04 (what is current, what is still open)

Numbers above are the **only** performance measurements that exist. They were taken on 2026-12-03 on the Phase 20 code (head 64db00f + the `BillWorkflow.RunAsync` change), before the gap-closure wave 1
(`feature/final-production-gap-closure` @ 221e23b: BD-04b settle, BD-29/30 seating, over-tender rule, device-secret check on every HTTP call, waitlist promote). Those changes add one primary-key device lookup per API call from an
enrolled terminal (only when a secret is presented or enforcement is on; fpg-security ruling 4 recommends measuring it) and change seating paths, so the figures should be treated as **before wave 1, not re-measured**.

| Item | Current state | Source |
|---|---|---|
| Realistic pace, 50 devices, 100 tables, 1,000 items, 10 s think: submit p95 52 ms, finalize p95 26 ms, payment p95 31 ms, table map p95 30 ms, 0 errors, 0 lock waits | measured, within PF2 | section 3 |
| Flat out 30 clients: finalize p95 199 ms (was 2,217); 50 clients: 1,084 ms (was 5,246) | measured, same-session A/B | section 1 |
| Gap-free invoice numbers: 0 gaps, 0 duplicates in 8 runs (32.7k bills); GrandTotal = sum of payments for every settled bill | measured | section 1, `p20-gapfree-sql.txt` |
| **Miss 1:** throughput 27-29 bills/s flat out against 43 in the baseline (API CPU-bound, about 3.7 of 12 cores; cause of the roughly 20 % lower call rate not separated) | OPEN | section 1 |
| **Miss 2:** finalize p95 at 50 clients flat out 1.08 s (limit 0.75 s) | OPEN (PERF-001 stays PARTIALLY IMPLEMENTED in 03) | section 3 |
| **Miss 3:** burst-50 cold p95 0.95 s submit / 1.05 s request-bill (target below 0.8 s); warm-up service shows no measurable gain | OPEN | section 2 |
| Cold-start probes: sign-in 80-85 ms, menu 99-121 ms, table map 148-199 ms (still in the 40-190 ms band, no improvement from warm-up) | measured | section 2 |
| Soak / multi-hour run | **NOT RUN** | section 4 |
| Desktop UI-thread stalls and start-up; Android device start-up and WebView cost; commit-to-delivery event latency; reconnect storms; append/merge/refund/PDF/print paths under load; real LAN and a separate server PC | **NOT MEASURED** | section 4 |

Verdict wording for 37: performance is **adequate at realistic restaurant pace on the developer laptop** (the owner's 5-50 device profiles, server side, loopback), **not proven** under a multi-hour soak, on a real LAN,
on the client machine, or after wave 1.

**Delivered 2026-12-04:** the 5/15/30/50 profiles were re-run on the final 0.3.0 build (317b2db) and a 60-minute soak was run; the numbers are in section 8. Sections 1-6 stay as the Phase 20 record; where they disagree with section 8, section 8 is current.


## 8. Final (0.3.0): re-measurement, counter-lock investigation, 60-minute soak (2026-12-04)

Build under test: `fpg/perf` @ 317b2db (final gap-closure code, version 0.3.0, Release API, `ASPNETCORE_ENVIRONMENT=Development` so Server-Timing is on). Same laptop and protocol as sections 1-2 (i5-1235U 12 logical cores / 15.7 GB,
client + API + PostgreSQL 18.6 on one PC, loopback, fresh throwaway `hotelpos_perf_final_*` database per run, 3 minutes of load per profile, backups switched off in the throwaway database).
**Product code was not changed**; only the harness (`tools/HotelPOS.LoadTest`) was extended: SignalR event timing (cashier, kitchen and waiter hub connections; 20 sequential idle cycles before the load, then every cycle under load),
`--window-seconds` (p50/p95/p99 per time window to `<label>.windows.csv`), `--reports` (cold + warm timing of 14 report endpoints after the load), `run-profile.ps1 -WindowSeconds -Reports`. The idle cycles are reported as `idle:` rows and kept out of the load rows.
Raw files: `evidence/perf/final-*` (`.json` machine-readable incl. `Events` and `Probes`, `.txt` console output, `-apiproc.csv` API process samples, `-pgsamples.txt` 250 ms `pg_stat_activity` samples, `.windows.csv`, `final-gapfree-sql.txt`, `final-finalize-statement-trace.txt`, `final-desktop-startup.txt`).
After every run `C:\ProgramData\HotelPOS\Backups` was compared before and after (28 files both times, no new file) and only the `hotelpos_perf_final_*` databases of this session were dropped (none left). Nothing else was started in parallel with a measurement.

### 8.1 Profiles next to Phase 20 (0 errors, every BillRequested event delivered, in every run)

| Step (final p50 / p95 / p99 ms, change of p95 against Phase 20 section 2) | small 5 | medium 15 | large 30 | stress 50 |
|---|---|---|---|---|
| table map | 30/47/56 (**+171 %**) | 71/121/141 (**+120 %**) | 126/214/284 (**+66 %**) | 201/344/478 (**+34 %**) |
| submit order | 43/56/74 (+11 %) | 83/106/121 (-13 %) | 158/205/235 (-4 %) | 252/343/395 (-4 %) |
| kitchen start | 18/24/32 (+10 %) | 38/52/63 (-15 %) | 84/122/142 (-3 %) | 150/220/254 (-3 %) |
| kitchen ready | 19/25/30 (+11 %) | 38/53/63 (-14 %) | 85/123/142 (-3 %) | 155/227/257 (+1 %) |
| serve | 21/28/33 (+6 %) | 42/57/66 (-16 %) | 89/128/151 (-3 %) | 154/224/258 (-3 %) |
| request bill | 30/40/61 (+12 %) | 59/77/90 (-15 %) | 118/161/189 (-7 %) | 198/271/319 (-9 %) |
| **finalize** | 25/32/43 (+6 %) | 52/71/84 (-15 %) | 117/174/238 (-13 %) | 225/**741**/1,184 (-32 %) |
| payment | 33/42/64 (+10 %) | 63/82/94 (-15 %) | 124/168/193 (-6 %) | 204/283/329 (-5 %) |
| group left | 26/32/39 (+3 %) | 50/65/76 (-15 %) | 100/138/164 (-5 %) | 170/241/275 (-4 %) |
| Cycles in 3 min / bills per s (Phase 20) | 3,546 / 19.4 (3,919 / 21.5) | 5,277 / 28.9 (5,327 / 29.1) | 5,232 / 28.6 (5,350 / 29.2) | 4,974 / 27.2 (5,012 / 27.3) |

Realistic pace (stress 50 devices, 100 tables, 1,000 items, 10 s think; Phase 20 in brackets): table map 21/35/41 ([19/30/43] +20 %), submit order 34/49/59 ([32/52/66]), kitchen start / ready 14/19/24 ([13/19/27]), serve 16/21/27 ([15/21/40]),
request bill 22/29/36 ([20/31/73]), finalize 18/24/30 ([17/26/49]), payment 23/31/37 ([22/31/68]); 896 cycles (897), 0 errors, API CPU about 0.1 core.

Cold burst (50 clients, first cycle all at once, tool option `--no-stagger`, 10 s think after; p95 ms, Phase 20 in brackets): submit order **734** ([951], now under 0.8 s), request bill **888** ([1,048], still over), finalize 374 ([306], +22 %), kitchen start 251 ([177], +41 %),
kitchen ready 97 ([79]), serve 178 ([124]), payment 47 ([65]), table map 206 ([145], +42 %). One burst per build, 906 cycles: the small steps move by tens of percent between runs, only submit order and request bill are the burst targets.

Cold / warm probes (first call after API start, then 20 warm calls, p50 ms; three runs): sign-in 78-85 cold / 70-73 warm, menu 103-113 cold / 17-24 warm, table map 164-173 cold / 11-15 warm, active orders 43-45 / 2.6-3.2, kitchen board 119-136 / 5.5-6.7, dashboard 93-97 / 7-9. Same band as Phase 20 (cold 40-190 ms); the warm-up service still shows no measurable gain.

**Regression flags (> 20 %):**
1. **Table map p95 is slower under load on every flat-out profile (+34 % to +171 %).** It is the only step that moves. At realistic pace the change is +20 % (30 to 35 ms, ten times inside its limit) and the idle warm probe is unchanged (p50 11-15 ms), so the extra cost is per-query waiting once the server is busy.
   The gap-closure added work to the table-map read (diff of `GetTableMap.cs` and the new `PaidSeatedHolders` query for paid-seated chairs, BD-29; the EF trace shows about ten sequential queries per table-map call, among them the paid-seated and reservation queries); a hop under saturation costs 10-25 ms.
   This is the likely cause, **not proved by an A/B** on the old build. Absolute values stay far inside the 500 ms table-refresh limit (344 ms at 50 clients flat out, 35 ms realistic). No code change: a single combined query would be a cleaner fix but the measured reason is only a regression inside the limit.
2. Small profile: every step +3 % to +12 % and 9 % fewer cycles (19.4 against 21.5 bills/s). Inside the 10-15 % run-to-run drift seen in Phase 20 but one-directional; treated as noise plus the table-map cost.
3. Cold burst: finalize +22 %, kitchen start +41 %, serve +44 %, kitchen ready +22 %, table map +42 %: one-shot cold run (906 cycles), absolute values 97-374 ms; submit order -23 %, request bill -15 %, payment -27 % in the same run.
4. A second stress run (`final-stress-m1000-run2`) was taken with a whole-machine CPU sampler running (Get-Counter and WMI every 3 s); it was **30 % slower in every step** (18.6 bills/s, every p95 +43 % to +54 % against run 1, finalize p95 801 ms) and is **excluded from the comparisons**
   (observer effect or machine state after the 60-minute soak, not separated). Kept as evidence for the machine CPU and report timings only.

Throughput is unchanged within noise (28.9 / 28.6 / 27.2 bills/s at 15 / 30 / 50 clients, Phase 20 29.1 / 29.2 / 27.3). Gap-free and money proof of all runs (`final-gapfree-sql.txt`): in every database settled bills = numbered bills = distinct numbers, numeric tail 1..N, **0 gaps, 0 duplicates**
(3,566 / 5,297 / 5,252 / 4,994 / 3,621 / 916 / 906 / 24,132 invoices) and `Bills.GrandTotal` equals the sum of the payments of every settled bill (0 mismatches; for example 8,697,653.00 against 8,697,653.00 after the soak). The counter equals the number of bills in each database.

### 8.2 Remaining invoice-counter contention under stress

Evidence (stress 50 clients flat out, `pg_stat_activity` sampled about every 270 ms, samples with all 50 connections open):

| Run | samples | avg blocked backends | max | samples with at least one waiter | Lock waits on the `InvoiceCounters` upsert | active backends (avg) | finalize p95 (client / server / database) |
|---|---|---|---|---|---|---|---|
| Phase 20 "after" | 250 ms samples | 2.3 | n/a | n/a | 100 % | n/a | 1,084 / n/a / n/a |
| final run 1 | 680 | 2.65 | 13 | 70 % | 474 of 474 (100 %) | 7.9 | 741 / 675 / 620 ms |
| final run 2 (instrumented) | 710 | 1.97 | 26 | 56 % | 397 of 397 (100 %) | 6.1 | 801 / 690 / 623 ms |

- The counter row is still the only thing the database makes anyone wait for, and the finalize time at 50 flat out is almost entirely database time (620 of 675 ms server p95): the queue sits in front of the counter upsert.
- Statements that run while the counter row is locked now (EF command trace of one finalize, `final-finalize-statement-trace.txt`): the upsert, the duplicate-skip `SELECT EXISTS`, the `UPDATE "Bills"` (number), the `INSERT "AuditLogs"`, `COMMIT`. That is three statements plus the commit (13 before Phase 20). Little's law on run 1 (2.65 waiters at 27 bills/s) gives an average wait of about 100 ms in the queue, far more than three statements take on a quiet server, so under this load each step under the lock
  also waits for CPU like every other request (an inference, not separately measured); whole-machine CPU during the instrumented stress run was 68-85 % (API process 26 % = 3.1 of 12 hardware threads; per-process PostgreSQL and load-tool CPU were not captured, the counters returned 0).
  So at 50 devices flat out the ceiling is the machine as a whole plus the one-row queue, not the lock alone.
- Candidate gains that remain, **not implemented**: (a) save the bill UPDATE and the audit INSERT in one `SaveChanges` (one round trip less under the lock) - blocked by the xmin row version, which changes with that save and is returned to the client, and by the audit order (AuditBehavior records after the handler);
  (b) fold the duplicate-skip check into the UPDATE, relying on the unique index - touches the duplicate loop that protects against a mid-year reset-period change. Each removes one hop under the lock, which matters only above roughly 25 bills/s; a venue with 50 devices at the realistic pace issues 5 bills/s, where lock waits are 0 and finalize p95 is 24 ms.
- **Ruling (ledgered): no code change.** There is no measured reason that outweighs a change to the numbering transaction (gap-free, no duplicates, per series and business day, audit rows quoting the number, one transaction) for a gain that only shows at five times the realistic rate and that run-to-run noise (741 and 801 ms in two runs, 1,084 ms in Phase 20) already hides.
  The gap-free and totals-reconcile SQL checks were re-run after **every** stress and soak run (all clean). Application and Api test suites were therefore not re-run for this section (no product code touched).
- Still open (not new): invoice numbers are not in `FinalizedAt` order under contention (`FinalizedAt` is stamped before the wait for the counter lock); numbers are gap-free and unique.

### 8.3 Soak: 60 minutes, medium profile, sustained

Setup: 15 clients, 30 tables, 500 items, think time 2 s (0.5x-1.5x), 60.7 minutes; one cycle per client every 2.3 s gives 6.7 bills/s, 60 calls/s, about 2.5 times the realistic stress pace of 5 bills/s. `final-soak-medium-m500*`. Sampling every 60 s (process) and per 5-minute window (latency).
**Result: 24,112 cycles, 24,132 bills, 0 errors, 24,132 of 24,132 BillRequested events delivered, 0 conflicts.**

| Window (s) | calls | p50 / p95 / p99 / max ms (all steps) |
|---|---|---|
| 0 | 18,253 | 18.0 / 33.9 / 45.7 / 116 |
| 300 | 18,540 | 18.7 / 35.7 / 44.3 / 173 |
| 600 | 18,554 | 18.0 / 35.2 / 49.3 / 123 |
| 900 | 18,699 | 17.9 / 33.5 / 47.3 / 171 |
| 1,200 | 18,331 | 19.6 / 38.1 / 53.5 / 600 |
| 1,500 | 18,196 | 25.0 / 43.5 / 56.3 / 178 |
| 1,800 | 18,236 | 25.0 / 43.1 / 54.7 / 227 |
| 2,100 | 17,616 | 30.5 / 56.1 / 74.6 / 196 |
| 2,400 | 17,146 | 31.7 / **72.5** / 170 / 1,301 (a table map call) |
| 2,700 | 18,205 | 21.3 / 44.6 / 62.3 / 175 |
| 3,000 | 18,177 | 22.9 / 49.7 / 69.9 / 231 |
| 3,300 | 17,629 | 29.8 / 57.4 / 78.7 / 159 |

- **Latency drift: moderate, not monotone.** p95 of all steps averaged 34.9 ms in the first three windows and 50.6 ms in the last three (+45 %), peaking at 72.5 ms around 40 minutes and falling back to 44-57 ms. The drift is in the write steps (finalize p95 22.6 to 36.6 ms, submit order 46 to 75, payment 28 to 51, request bill 26 to 42); table map did not drift (42 to 38 ms).
  Cause not isolated: growth of the database to 24k bills / 24k orders / 24k audit rows, or background work (autovacuum, checkpoint, Windows); the non-monotone shape points to background work. Whole-run step p95: submit 68.5, table map 45.4, payment 48.4, request bill 40.7, finalize 34.7 ms, everything far inside the limits.
- **Memory: no leak signature in one hour, not conclusive for longer.** API working set 278 MB (first ten samples) to 293 MB (last ten), range 270-305 MB, slope +0.31 MB/min on a saw-tooth (GC); private bytes 115 to 134 MB (+0.37 MB/min, +19 MB over the hour, last samples flat at 133-134 MB); handles 738 to 774; threads 36 to 36 (30-45); API CPU 1.1 % to 1.8 % of the machine (0.13 to 0.22 core).
  A slope of 19 MB per hour on a heap that is still warming is a plateau-or-slow-growth reading; a multi-hour run is needed to rule a slow leak out.
- **PostgreSQL connections stable:** 2-11 for the database (average 6.7 to 7.7), no growth trend, no connection exhaustion; the 60 s samples never saw a database lock wait (0 of 60).
- **Invoices gap-free and totals reconcile at the end:** 24,132 settled bills, numbers 1..24,132, 0 gaps, 0 duplicates, counter 24,132; sum of bill totals 8,697,653.00 = sum of payments 8,697,653.00; every order in status 10 (Completed).
- Events in the soak (request sent to receipt at the right role's client, p50 / p95 / p99 ms): kitchen ticket created 38 / 67 / 88, order ready 17 / 29 / 40, bill requested 24 / 38 / 53, payment completed 26 / 46 / 63; server stamp to receipt 0.3-0.9 ms p50, 0.7-1.9 ms p95.

### 8.4 Client-side numbers that could be measured without a human

**SignalR event propagation (new in this section), loopback, the load tool's own hub clients on the same PC** (a client for the cashier, the kitchen and the waiter role). Two numbers per event: "request sent to client" = from the moment the causing HTTP request left the tool to the moment the right client received the event (includes the request's own server time and commit);
"server stamp to client" = receive time minus the event's own `OccurredAtUtc` (same clock, the server-to-client hop only). p50 / p95 ms:

| Event | idle (20 cycles): request to client | idle: stamp to client | realistic 50 devices: request to client | realistic: stamp to client | 15 clients flat out: stamp to client | 50 clients flat out: request to client | 50 flat out: stamp to client |
|---|---|---|---|---|---|---|---|
| KitchenTicketCreated (order submitted, kitchen role) | 31 / 42 (max 650 cold) | 0.3 / 0.5 | 32 / 47 | 0.2 / 0.5 | 5 / 13 | 259 / 364 | 45 / 122 |
| OrderReady (kitchen ready, waiter) | 14 / 17 | 0.4 / 0.8 | 14 / 19 | 0.4 / 0.6 | 5 / 14 | 168 / 260 | 49 / 121 |
| BillRequested (cashier) | 21 / 27 | 0.8 / 1.1 | 20 / 28 | 0.8 / 1.3 | 6 / 15 | 205 / 298 | 48 / 120 |
| PaymentCompleted (cashier) | 23 / 40 | 0.4 / 2.1 | 22 / 29 | 0.3 / 0.7 | 5 / 14 | 210 / 308 | 43 / 119 |

Every event of every run arrived (no `MISSED` row). The hop itself is about 1 ms; the large flat-out numbers are the load tool's receiving threads and the API sharing a saturated CPU, i.e. a measure of the test rig, not of a restaurant LAN. A real kitchen screen's render time and Wi-Fi are **not** included.

**Desktop start-up** (`final-desktop-startup.txt`): WPF Release build of the Desktop project started with `--profile perfmeasure`, `PerformanceTrace` on, against the throwaway API on the same PC (a window did open on the desktop; its settings and log files were deleted afterwards), four starts in a row, process launch to the log line "start-up flow finished" (login screen is shown):
**1.5 s, 1.07 s, 1.08 s, 1.08 s wall time** (250 ms polling granularity); inside the process the stopwatch reads main window shown 298-313 ms after the host started and start-up flow finished 415-650 ms after (includes the server-info call). This is **warm** (the files had just been built and run; a cold first start after a reboot and a first-time JIT of a freshly installed build were not measured), to the sign-in screen, not to the first interactive menu or table map.
**Navigation / button / cart / chair stopwatch not measured**: it needs a signed-in session in the WPF window (UI automation of a real login was out of reach for an unattended run). **No UI-thread or Android number is claimed.**

### 8.5 Reports (after 3,621 bills, flat-out stress run 2 database; seconds per call, cold = first call, warm = p50 of the next five)

Dashboard 0.21 cold / 0.10 warm; daily sales 0.06 / 0.01; hourly 0.04 / 0.01; item sales 0.17 / 0.14; category sales 0.15 / 0.07; payments 0.05 / 0.01; taxes 0.11 / 0.06; waiters 0.08 / 0.03; kitchen 0.07 / 0.02; floor performance 0.09 / 0.08; profit and loss 0.10 / 0.03; outstanding 0.05 / 0.005;
daily sales as PDF 0.69 / 0.04; daily sales as **Excel 4.5 s cold** / 0.04 warm (first Excel export after API start; a one-off JIT and library load). The other JSON and PDF reports are well inside 2 s even cold; the **first Excel export after a restart is not** (4.5 s). Only 3.6k bills deep; the soak's 24k-bill database was not queried (the run dropped it).

### 8.6 Owner's targets (server side, loopback, the numbers above; "Not measured" where it needs a UI or a device)

| Target | Result | Verdict |
|---|---|---|
| Button response 100 ms | UI thread, not measured | **Not measured** |
| Cart / chair selection 100 ms | UI thread, not measured (server seat / chair calls were not timed separately) | **Not measured** |
| Menu search 200 ms | client-side search over the cached menu, not measured; menu fetch warm p50 17-24 ms, p95 22-32 ms | **Not measured** (fetch only) |
| Warm navigation 250 ms | needs signed-in WPF, not measured; data behind a screen: table map p95 35 ms realistic, kitchen board 5.5-6.7 ms, dashboard 7-9 ms warm | **Not measured** (server part inside it) |
| Table refresh 500 ms | table map p95 35 ms realistic, 121 ms at 15 flat out, 214 ms at 30, 344 ms at 50 flat out; refresh paint on the client not measured | **Met (server side)** |
| Kitchen event 500 ms | order to kitchen client p95 47 ms realistic, 364 ms at 50 flat out; server hop 0.5 ms (realistic) / 122 ms (50 flat out) | **Met (loopback, tool client; not a kitchen screen render)** |
| Order / append submit 750 ms | submit order p95 49 ms realistic, 106 / 205 / 343 ms at 15 / 30 / 50 flat out, 734 ms in the cold burst; **append / additional order not measured** | **Met for create + submit; append Not measured** |
| Bill generation 750 ms | request bill p95 29 ms and finalize 24 ms realistic; finalize 71 / 174 ms at 15 / 30 flat out; **finalize 741 ms at 50 flat out (801 ms in a second run)**; cold burst request bill 888 ms, finalize 374 ms | **Met** at realistic pace and up to 30 flat out; **50 flat out borderline (741-801 ms)**; **cold burst request bill Not met (888 ms)** |
| Local payment 1 s | payment p95 31 ms realistic, 283 ms at 50 flat out, 47 ms cold burst | **Met** |
| Common reports 2 s | 12 JSON reports and PDF: cold <= 0.21 s after 3.6k bills; first Excel export after start 4.5 s (warm 0.04 s) | **Met** for the JSON / PDF reports; **Excel cold first call Not met (4.5 s)** |
| Warm start-up 3 s | process launch to login screen 1.07-1.08 s warm (1.5 s on the first of four starts), to the sign-in screen only | **Met (warm, to sign-in)**; cold boot start and first interactive screen **Not measured** |
| (PF2) Throughput above 43 bills/s | 27.2 bills/s at 50 flat out (28.9 at 15, 28.6 at 30) | **Not met** (unchanged from Phase 20) |
| (PF2) Burst cold p95 below 0.8 s | submit 734 ms, request bill 888 ms | **Not met** (submit now under, request bill over) |

### 8.7 Still not measured

Desktop UI-thread stalls, button / cart / chair / search / navigation stopwatch, first interactive screen and cold boot start-up; Android (device, WebView); the real restaurant LAN and a separate server PC; any run longer than one hour (a slow leak below 20 MB/hour cannot be excluded);
append / merge / refund / held-order / print paths under load; PostgreSQL's and the load tool's own CPU share; `pg_stat_statements`; a forced-rollback load run; reports on a database of 24k bills; a comparison run of the pre-gap-closure build for the table-map cost.
Differences below about 15 % between single runs on this laptop are inside its noise (second stress run 30 % slower than the first with a sampler attached).
