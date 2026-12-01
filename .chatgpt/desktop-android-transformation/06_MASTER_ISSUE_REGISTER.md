# 06 Master Issue Register
| ID | Sev | Issue | Source | Status |
|---|---|---|---|---|
| WEB-1 | Med | Standalone WASM/PWA removed | prompt §1 | AUTOMATED TEST VERIFIED |
| WEB-2 | Med | Cookie `/api/auth/web/*` removed | audit 02 | AUTOMATED TEST VERIFIED |
| CI-1 | High | `.github/workflows` empty — no automated regression/vuln gate | Phase 1 | ANALYZED |
| DOC-1 | Low | Ops/architecture docs rewritten for Android-only phones (phase-* history docs left as historical) | Phase 1 | IMPLEMENTED |
| SEC-1 | ? | Committed authentication caches — **unverified**, check `git ls-files` for token/cache files | prompt §10 | NOT STARTED |
| SEC-2 | ? | Insecure production transport (HTTP/HSTS/cleartext Android) | prompt §10 | NOT STARTED |
| SEC-3 | ? | SignalR hub authorization / group scoping | prompt §10 | NOT STARTED |
| SEC-4 | ? | Idempotency recovery races (HPOS-005 claims fixed) | prompt §10 | NOT STARTED |
| SEC-5 | ? | Bill ownership validation | prompt §10 | NOT STARTED |
| SEC-6 | ? | Missed realtime events on reconnect | prompt §10 | NOT STARTED |
| SEC-7 | ? | Build enforcement (warnings/advisories) | prompt §10 | NOT STARTED |
| SEC-8 | ? | Dependency advisories (AngleSharp 1.3.0 moderate, test-only) | baseline log | ANALYZED |
| HW-1 | — | Physical printer, device, clean-VM install unverified | env | BLOCKED (no hardware) |
| BL-1 | Low | Stale KOT header assertion (still two KOT header formats: `KitchenTickets.cs:175` vs `SeatingLabel.FormatKotHeader`) | baseline | AUTOMATED TEST VERIFIED (test fixed); format unification → Phase 7 |
| BL-2 | Med | Day-end 422 = test-only collision on static `BackupService.Gate` | baseline | AUTOMATED TEST VERIFIED (tests serialised) |
| ENV-1 | Low | Running full sln tests concurrently causes false failures/hang; Desktop.Tests silently uses stale binaries after BG1002 | baseline | ANALYZED (documented in 13) |
| FLK-1 | Med | `OrdersApiTests...PublishesEveryEventToOtherTerminals` misses SignalR events under full-suite load (passes 3/3 alone) | Phase 2 gate | ANALYZED → Phase 3 (SEC-6) |
