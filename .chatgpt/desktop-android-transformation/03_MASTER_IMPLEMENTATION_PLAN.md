# 03 Master Implementation Plan
Phases per master prompt §12. Each phase: analyse → plan → implement → build → test → regress → review → document → commit. Gate failures stop the phase.

| # | Phase | Scope summary | Gate |
|---|---|---|---|
| 1 | Audit & dependency analysis | Baseline build/tests at `8a758a1`, architecture audit, Web impact | docs 00-06, baseline recorded |
| 2 | Remove Blazor WASM/PWA | Per `02_DEPENDENCY_REMOVAL_PLAN.md` | solution + Android build, Api/Client tests green, grep clean |
| 3 | Security & production hardening | Re-verify each finding (auth caches in git, prod transport/HTTPS, SignalR auth, idempotency races, bill ownership, missed realtime events, build enforcement, advisories); add CI workflow | findings closed w/ tests |
| 4 | Shared design system | Tokens (light/dark), status colours, spacing, touch targets, states (skeleton/empty/error/offline) for WPF + Client.Shared CSS | style review + tests |
| 5 | Windows adaptive UI per role | 1024×768 → 4K, DPI 100–200% | render matrix |
| 6 | Android adaptive UI | 360×640 … 1280×800, bottom nav, master-detail tablets | bUnit + viewport checks |
| 7 | Workflow verification | tables/chairs/portions/stock/KOT/billing | scenario tests |
| 8 | Concurrency/stock/finance | oversell, idempotency, GST/rounding, refunds, shift close | concurrent tests |
| 9 | Full regression | all suites | 0 fail |
| 10 | Installers/APK/hardware/UAT | build artefacts; hardware **pending** unless physically tested | honest status |

Assumption log: ambiguous items default to the simplest option preserving current behaviour (recorded in `05`).
