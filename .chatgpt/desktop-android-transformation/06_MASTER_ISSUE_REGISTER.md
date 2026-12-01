# 06 Master Issue Register
| ID | Sev | Issue | Source | Status |
|---|---|---|---|---|
| WEB-1 | Med | Standalone WASM/PWA removed | prompt §1 | AUTOMATED TEST VERIFIED |
| WEB-2 | Med | Cookie `/api/auth/web/*` removed | audit 02 | AUTOMATED TEST VERIFIED |
| CI-1 | High | `.github/workflows` empty — no automated regression/vuln gate | Phase 1 | ANALYZED |
| DOC-1 | Low | Ops/architecture docs rewritten for Android-only phones (phase-* history docs left as historical) | Phase 1 | IMPLEMENTED |
| SEC-1 | High | Committed auth cache `.tokcache.json` (expired tokens) | audit | AUTOMATED TEST VERIFIED (history not rewritten) |
| SEC-2 | Med | http accepted to any host; cleartext residual by LAN design | audit | AUTOMATED TEST VERIFIED (residual documented) |
| SEC-3 | Med | Hub station groups joinable by any role | audit | AUTOMATED TEST VERIFIED |
| SEC-4 | - | Idempotency races reviewed; business-level unique keys close them | audit | AUTOMATED TEST VERIFIED (no defect) |
| SEC-5 | - | Bill ownership present; RequestBill test added | audit | AUTOMATED TEST VERIFIED |
| SEC-6 | High | Missed realtime events: no resync after hub loss; group-join gap | audit | (b) AUTOMATED TEST VERIFIED, (a) BUILD VERIFIED (GAP-1) |
| SEC-7 | Med | Warnings-as-errors path bug; no CI | audit | IMPLEMENTED (CI workflow not yet run) |
| SEC-8 | Low | Only test-only AngleSharp moderate advisory | scan | AUTOMATED TEST VERIFIED |
| HW-1 | — | Physical printer, device, clean-VM install unverified | env | BLOCKED (no hardware) |
| BL-1 | Low | Stale KOT header assertion (still two KOT header formats: `KitchenTickets.cs:175` vs `SeatingLabel.FormatKotHeader`) | baseline | AUTOMATED TEST VERIFIED (test fixed); format unification → Phase 7 |
| BL-2 | Med | Day-end 422 = test-only collision on static `BackupService.Gate` | baseline | AUTOMATED TEST VERIFIED (tests serialised) |
| ENV-1 | Low | Running full sln tests concurrently causes false failures/hang; Desktop.Tests silently uses stale binaries after BG1002 | baseline | ANALYZED (documented in 13) |
| FLK-1 | Med | Root cause = hub group-join gap (SEC-6b) | Phase 2 | AUTOMATED TEST VERIFIED |
| ENV-2 | High (test infra) | Concurrent WebApplicationFactory start-up gives random ObjectDisposed failures | Phase 3 | AUTOMATED TEST VERIFIED |
| GAP-1 | Low | No unit test for WebRealtimeClient resync-after-loss nor for a refused station rejoin (needs a hub fake) | Phase 3 + review | NOT STARTED |
| DEC-1 | Med | Inventory-unit conversion not implemented (1 portion = 1 count, owner decision); prompt §5/§7 asks for conversion by defined unit | Phase 7 | NEEDS OWNER DECISION |
| DEC-2 | Low | Tracking off does not re-open a sold-out dish | Phase 7 | NEEDS OWNER DECISION |
| DOC-2 | Low | docs/ops/12 says no portions column in import; a test imports multi-portion workbooks | Phase 7 | NOT STARTED |
| THIN-1 | Low | Waiting list and order transfer have one test each; no multi-terminal or soak testing | Phase 7/8 | NOT STARTED |
