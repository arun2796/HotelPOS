# 06 Master Issue Register
| ID | Sev | Issue | Source | Status |
|---|---|---|---|---|
| WEB-1 | Med | Standalone WASM/PWA must be removed (out of product scope, extra attack surface) | prompt §1 | ANALYZED |
| WEB-2 | Med | Cookie-based `/api/auth/web/*` is browser-only | audit 02 | ANALYZED |
| CI-1 | High | `.github/workflows` empty — no automated regression/vuln gate | Phase 1 | ANALYZED |
| DOC-1 | Low | Ops docs instruct browser `/app` install | Phase 1 | ANALYZED |
| SEC-1 | ? | Committed authentication caches — **unverified**, check `git ls-files` for token/cache files | prompt §10 | NOT STARTED |
| SEC-2 | ? | Insecure production transport (HTTP/HSTS/cleartext Android) | prompt §10 | NOT STARTED |
| SEC-3 | ? | SignalR hub authorization / group scoping | prompt §10 | NOT STARTED |
| SEC-4 | ? | Idempotency recovery races (HPOS-005 claims fixed) | prompt §10 | NOT STARTED |
| SEC-5 | ? | Bill ownership validation | prompt §10 | NOT STARTED |
| SEC-6 | ? | Missed realtime events on reconnect | prompt §10 | NOT STARTED |
| SEC-7 | ? | Build enforcement (warnings/advisories) | prompt §10 | NOT STARTED |
| SEC-8 | ? | Dependency advisories (AngleSharp 1.3.0 moderate, test-only) | baseline log | ANALYZED |
| HW-1 | — | Physical printer, device, clean-VM install unverified | env | BLOCKED (no hardware) |
| BL-1 | Low | Stale KOT header assertion in `TableChairOrderAcceptanceTests` (+ two KOT header formats: `KitchenTickets.cs:175` vs `SeatingLabel.FormatKotHeader`) | baseline | ANALYZED |
| BL-2 | Med | `FullBusinessDayScenarioTests` Scenario H: `POST /api/day-end` → 422 | baseline | ANALYZED (cause unknown) |
| ENV-1 | Low | Running full sln tests concurrently causes false failures/hang; Desktop.Tests silently uses stale binaries after BG1002 | baseline | ANALYZED (documented in 13) |
