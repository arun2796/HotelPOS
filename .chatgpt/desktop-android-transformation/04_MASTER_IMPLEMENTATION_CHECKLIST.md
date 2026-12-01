# 04 Master Implementation Checklist
Statuses: NOT STARTED · ANALYZED · IN PROGRESS · IMPLEMENTED · BUILD VERIFIED · AUTOMATED TEST VERIFIED · MANUALLY VERIFIED · UAT VERIFIED · PRODUCTION VERIFIED · BLOCKED

| ID | Item | Status |
|---|---|---|
| P1.1 | Repo/dependency inventory | ANALYZED |
| P1.2 | Baseline build & tests at `8a758a1` | AUTOMATED TEST VERIFIED (2 baseline failures logged) |
| P1.3 | Web removal impact analysis (02) | ANALYZED |
| P1.4 | Re-verify prior audit findings against current source | NOT STARTED |
| P2.1 | Remove Web project, API wiring, WebAuth, WASM packages, docs | AUTOMATED TEST VERIFIED (Android Debug build OK; Api 262/263 + 1 load-flaky FLK-1; Client 268/268). Device not verified |
| P3.1–P3.8 | Security items SEC-1..8 | AUTOMATED TEST VERIFIED (see 11; GAP-1 open) |
| P3.9 | CI workflow (build, test, vuln gate) | IMPLEMENTED (not yet run on a runner) |
| P4 | Design system | IMPLEMENTED (gap audit done; kitchen distance sizing added; Client.Tests subset 28/28; not visually verified) |
| P5 | Windows adaptive role UI | AUTOMATED TEST VERIFIED for the 8 core screens at 11 sizes (L-1..L-4 fixed); window-resize, touch, physical monitors PENDING; admin/report forms not in matrix |
| P6 | Android mobile/tablet adaptive UI | AUTOMATED TEST VERIFIED for 8 page snapshots x 11 viewports x 2 themes in headless Chromium (A-1..A-3 fixed); no device/WebView/chrome/dialogs verified |
| P7 | Business workflow verification | AUTOMATED TEST VERIFIED (10: requirement-to-test map; 6 new stock-rule tests); 3 owner decisions open (inventory-unit conversion, tracking-off semantics, import docs) |
| P8 | Concurrency, stock and financial accuracy | AUTOMATED TEST VERIFIED (7 000 random bills, 14-way stock race); multi-terminal / soak / payment-gateway not tested |
| P9 | Full cross-platform regression | AUTOMATED TEST VERIFIED (14): 1 917 passed, 0 failed, one PC, Debug |
| P10 | Installer / APK / printer / UAT | installer + APK **NOT BUILT (owner instruction)**; UAT sheet written (17); hardware BLOCKED; UAT not run |
