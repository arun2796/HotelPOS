# 25 Performance Results (Phase 20, PF2 validation, PERF-001)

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

**pending: performance + soak** - a later agent on a quiet machine will re-run the 5/15/30/50 profiles on the post-wave-2 build and a soak. Its numbers go here (new section 8); until then nothing above is claimed for the final build.
