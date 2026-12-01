# Project context

## Baseline

| Item | Value |
|---|---|
| Repository root | `C:\a-personal\Project\HotelPOS` |
| Product root | `Restaurant_Pos/` |
| Branch / audited commit | `jeeva` / `b2fedaf8e5ebdf490ec56a1dc1fb98cf835dc65f` |
| Worktree state at start | Clean |
| CodeGraph index | Not present |
| Audit date | 2026-11-29 |

## Confirmed solution composition

`HotelPOS.Api`, `Application`, `Domain`, `Infrastructure`, `Contracts`, `Client.Shared`, `Desktop` (WPF), `Web` (Blazor), and `Android` (MAUI Blazor Hybrid); test projects for API, application, domain, desktop and client; licence-generator and load-test tools.

The repository states .NET 10 / EF Core 10 / PostgreSQL as the stack. This must be validated from project and lock/configuration sources during the audit. Existing phase documents and images are historical evidence only.

## Audit constraints

No application-code, dependency, migration, production-data, commit, or deployment change is authorized. Scratch/runtime checks must not target production. Physical-device, printer, installer and credentials-dependent flows require explicit evidence or are reported as unverified.

## Executed environment and verification

- Windows host with .NET SDK `10.0.300`; `maui-android` and `wasm-tools` workloads present.
- Full solution test invocation completed with exit code 1. Test totals and failure evidence are preserved in `audit/evidence/TEST_EXECUTION.md`.
- Static source review covered core order/stock/kitchen/billing, MediatR transaction and after-commit behavior, API controllers/auth/idempotency, licensing/update signing, Android lifecycle/alerts, database configuration/migration inventory, and build/dependency declarations.
