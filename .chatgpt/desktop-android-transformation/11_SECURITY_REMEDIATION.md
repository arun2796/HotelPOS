# 11 Security Remediation

**Status:** Phase 3 NOT STARTED. Phase 2 side effects so far:
- Removed cookie-based `/api/auth/web/*` (CSRF-sensitive surface) and WASM hosting → smaller attack surface (IMPLEMENTED, AUTOMATED TEST VERIFIED by `WebHostingTests`).
- Vulnerability scan after removal: only `AngleSharp 1.3.0` (Moderate, test-only). The previously flagged `Components.WebAssembly.Server` advisory is gone with the package.
- Open: FLK-1 (events missed under load) to be analysed under "missed real-time events".
