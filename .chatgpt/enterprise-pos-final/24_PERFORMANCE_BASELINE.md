# 24 Performance Baseline

First measured baseline of the **server** on `feature/enterprise-restaurant-pos-final` @ the Phase 2B gate (2026-12-02),
taken *before* any optimisation. Re-run the same profiles after Phase 16 and compare. Raw results: `evidence/perf/*.json`
(machine-readable) and `*.txt` (console output). Nothing here is a claim of improvement.

## 1. How it was measured
| Item | Value |
|---|---|
| Tool | `tools/HotelPOS.LoadTest` + `tools/HotelPOS.LoadTest/run-profile.ps1` (this commit) |
| Machine | Intel Core i5-1235U, 12 logical cores, 15.7 GB RAM, Windows 11 — **client, API and PostgreSQL 18 on the same PC** (loopback, no real LAN) |
| Build | API in **Release**, `ASPNETCORE_ENVIRONMENT=Development` (demo data), .NET 10.0.300 |
| Database | A fresh throwaway database per run (`hotelpos_perf_*`, created and dropped by the script); demo floor (22 tables) + demo menu (19 items) topped up to the profile totals; scheduled backup switched off |
| Work per cycle | one customer, end to end: table map → create + submit order (1–3 items) → kitchen start + ready per ticket → serve → request bill → finalize → cash payment. One waiter, one kitchen and one cashier login shared by all clients; the cashier terminal has one open shift |
| Run length | 3 minutes of load per profile (not a soak test) |
| Probes | Before the load, one client alone: first call of each screen's endpoint after the API started (**cold**), then 20 sequential calls (**warm**; login 3 — the rate limiter allows about 10 sign-ins a minute) |
| Pace | **Flat out** (no pause between cycles) finds the ceiling; **think 10 s** (each client pauses 5–15 s between cycles, start staggered) is a busy-restaurant pace |

Not measured yet — see §6.

## 2. Profiles run
| Run | Concurrent clients | Tables | Menu items | Pace |
|---|---|---|---|---|
| small | 5 | 22 (demo floor is already above 10) | 200 | flat out |
| medium | 15 | 30 | 500 | flat out |
| large | 30 | 60 | 1,000 | flat out |
| stress | 50 | 100 | 1,000 | flat out |
| stress, think 10 s | 50 | 100 | 1,000 | realistic pace |
| stress, burst | 50 | 100 | 1,000 | 10 s fixed pause, all clients in lock-step from the first second |

## 3. Results — step latency, p95 in ms (p50 / p95 / p99)
Every run: 0 errors, every bill-requested event delivered to the cashier hub (cycles = events).

| Step | small (5) | medium (15) | large (30) | stress (50) | **stress, think 10 s** |
|---|---|---|---|---|---|
| table map | 12 / 17 / 24 | 25 / 35 / 47 | 35 / 47 / 76 | 40 / 57 / 105 | **20 / 30 / 44** |
| submit order | 29 / 42 / 59 | 51 / 64 / 84 | 53 / 68 / 92 | 55 / 71 / 122 | **29 / 47 / 55** |
| kitchen start | 14 / 20 / 29 | 26 / 35 / 50 | 27 / 37 / 57 | 28 / 39 / 85 | **12 / 19 / 22** |
| kitchen ready | 14 / 21 / 28 | 26 / 35 / 46 | 28 / 38 / 54 | 29 / 40 / 85 | **12 / 19 / 22** |
| serve | 16 / 23 / 34 | 31 / 40 / 55 | 32 / 42 / 61 | 33 / 45 / 83 | **13 / 20 / 24** |
| request bill | 25 / 37 / 54 | 45 / 59 / 78 | 48 / 63 / 89 | 49 / 65 / 116 | **21 / 32 / 37** |
| **finalize** | 23 / 35 / 54 | 55 / 104 / 209 | 63 / **2,217** / 4,849 | 67 / **5,246** / 10,293 | **18 / 29 / 46** |
| payment | 31 / 45 / 64 | 55 / 70 / 90 | 58 / 73 / 97 | 60 / 76 / 111 | **24 / 36 / 49** |
| Cycles completed (3 min) | 5,066 | 8,062 | 7,842 | 7,582 | 900 |
| Bills per second | 28 | 44 | 43 | 41 | 5 |
| Worst single call (finalize) | 266 ms | 672 ms | 13.4 s | 25.1 s | 226 ms |

### Screen probes — first call after start (cold) / then warm p50 (p95), ms
| Screen (endpoint) | small / 200 items | medium / 500 | large / 1,000 | stress / 1,000, think 10 s |
|---|---|---|---|---|
| Sign in (`POST auth/login`) | 76 / 76 (80) | 72 / 73 (73) | 74 / 71 (77) | 77 / 73 (75) |
| Menu (`GET menu`) | 115 / 12 (20) | 104 / 15 (24) | 125 / 25 (33) | 113 / 22 (26) |
| Table map (`GET tables`) | 183 / 9 (10) | 120 / 7 (16) | 130 / 10 (13) | 122 / 12 (15) |
| Active orders | 47 / 3 (5) | 150 / 4 (7) | 40 / 2 (4) | 44 / 2 (4) |
| Kitchen board | 91 / 5 (8) | 186 / 9 (32) | 88 / 4 (6) | 100 / 4 (7) |
| Dashboard | 92 / 7 (11) | 158 / 12 (17) | 126 / 9 (12) | 94 / 6 (8) |

### Burst case (50 clients, lock-step, cold server, first cycle at once)
`evidence/perf/baseline-stress-m1000-burst50.json`: p50 is normal (15–30 ms) but p95 = submit order 762 ms, request bill 819 ms, finalize 531 ms, table map 197 ms. Fifty devices hitting a freshly started server in the same second pay JIT/warm-up on the first cycle. The staggered run above shows steady state.

## 4. Findings
1. **Normal and busy operation is fast.** At a pace of one bill per client every ~10 s with 50 devices, 100 tables and a 1,000-item menu, every step's p95 is ≤ 47 ms and nothing fails. That is several times the load of any real restaurant (a 100-table room that seats each table about once an hour starts a bill roughly every 36 s in total, not 5 a second).
2. **PERF-001 — finalizing a bill serialises: the ceiling is about 43 bills/s (41–44 measured).** Flat out, throughput stays at 41–44 bills/s whether 15, 30 or 50 clients push, and `finalize` is the only step that grows without bound: p95 104 ms (15 clients) → 2.2 s (30) → 5.2 s (50), worst case 25 s. Every other step stays under ~125 ms p99 at 50 clients. A queue on one shared resource fits this shape. **Likely cause (not yet proven):** the invoice number counter. `InvoiceNumberService.NextAsync` increments one `InvoiceCounters` row and holds its lock until the finalisation transaction commits, on purpose, so numbers stay gap-free (GST). Confirm with `pg_locks` / `pg_stat_activity` sampling during a flat-out run before changing anything, and keep the numbering gap-free. Practical effect at real pace: none measured; it is a scalability ceiling, not a restaurant problem.
3. **Menu size shows in the menu endpoint.** Warm `GET menu` p50 12 ms (200 items) → 15 ms (500) → 25 ms (1,000). Acceptable; matters for the Android cache, which should not re-download the menu per tap (PF5).
4. **Sign-in costs about 72–76 ms** every time (password hashing), cold or warm. Fine, but a login storm at opening time of 30 devices is ~30 × 75 ms of CPU, and the login rate limiter allows ~10 attempts a minute per client IP (relevant when many devices share one NAT/IP).
5. **First request after a server start is 40–190 ms** for every screen (JIT, empty caches). Warm the API after start-up (a probe request per hot endpoint) before staff arrive.

## 5. Against the targets in the brief (PF2)
Server side only, loopback, realistic pace (`think 10 s` run); LAN and device time not included.

| Target (p95 unless stated) | Measured | Verdict |
|---|---|---|
| Dashboard and table-map refresh ≤ 500 ms | table map 30 ms, dashboard 8 ms (warm) | met |
| Order submission ≤ 750 ms | 47 ms | met |
| Additional-order submission ≤ 750 ms | not measured (append path not in the cycle) | **not measured** |
| Bill generation ≤ 750 ms | request bill 32 ms, finalize 29 ms | met at realistic pace; **exceeded flat out with ≥ 30 clients (PERF-001)** |
| Payment recording ≤ 1 s | 36 ms | met |
| Common report ≤ 2 s | dashboard 8 ms; the other reports not measured | **partly measured** |
| Kitchen event ≤ 500 ms after commit | events were all delivered; **latency not measured** | **not measured** |
| Cached menu search ≤ 200 ms, button feedback ≤ 100 ms, warm navigation ≤ 250 ms | client-side | **not measured** |
| Warm start ≤ 3 s, cold start ≤ 5 s | desktop/Android start-up | **not measured** |

## 6. Not measured yet (honest gaps, scheduled in Phase 16)
- **Desktop and Android client timings**: start-up, login screen, screen switching, menu search, chair selection, cart updates, memory, UI-thread stalls.
- **API process CPU and memory, PostgreSQL CPU, connection-pool use, slow-query list** (`pg_stat_statements`/`EXPLAIN` for the top statements): the script does not sample them yet.
- **SignalR delivery latency** (commit → event received) and reconnect storms.
- **Append (additional order), merges, chair allocation races, refunds, held orders, reports other than the dashboard, PDF/Excel export, printing** under load.
- **Sustained / soak runs** (hours), and runs on the real restaurant LAN with a real server PC.
- **Lock contention proof for PERF-001** (see §4.2).
- Tables below 22 cannot be tested: the demo floor already has 22.

## 7. Re-running
```powershell
cd Restaurant_Pos
.\tools\HotelPOS.LoadTest\run-profile.ps1 -Profile stress -Minutes 3 -MenuItems 1000 -ThinkMs 10000 `
    -Label stress-after -Machine "i5-1235U 12c 16GB" -OutDir ..\.chatgpt\enterprise-pos-final\evidence\perf
```
Needs the `HOTELPOS_TEST_POSTGRES` user variable and a PC with nothing else heavy running. The script creates and drops its own
`hotelpos_perf_*` database, binds the API to 127.0.0.1:5099 only and turns the scheduled backup off. **Never aim the load tool at a live venue.**

### Tool defects found and fixed while taking this baseline (so they are not mistaken for server problems)
- The tool sent more guests than a table seats; the server correctly refused with 400. Fixed: guests ≤ table seats.
- The API ignores `ASPNETCORE_URLS` and listens on `0.0.0.0:5000` unless started with `--urls` after `--`; the script now passes it.
- The API's scheduled backup writes into `C:\ProgramData\HotelPOS\Backups` a minute after start, even for a throwaway database: the first run of this baseline wrote two files there (deleted again; no older backup was touched). The script now switches backups off in the throwaway database and points the path at a temp folder.
