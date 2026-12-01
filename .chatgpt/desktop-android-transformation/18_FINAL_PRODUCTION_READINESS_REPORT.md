# 18 Final Production Readiness Report

Written for: the restaurant owner deciding whether to start user-acceptance testing. Branch `feature/desktop-android-transformation` (from `main` @ `8a758a1`), 2026-12-02.

## Verdicts
| | Verdict | Why |
|---|---|---|
| **Development readiness** | **READY** | 1 917 automated tests pass, 0 fail (14); both clients build; no known open defect in code |
| **UAT readiness** | **READY TO START, after a build** | The UAT sheet exists (`17`, 190 rows). **No installer or APK was built** (your instruction), so there is nothing to install yet |
| **Production readiness** | **NOT READY — not verified** | No real device, printer, clean-VM install, multi-terminal run, backup/restore drill or signed-off UAT has happened. Only automated, single-PC testing exists |

## What this effort changed
| Phase | Result | Status |
|---|---|---|
| 1 Audit | architecture + Web removal analysis; a true baseline found 2 test-side failures and unsafe test-run habits | AUTOMATED TEST VERIFIED |
| 2 Remove Blazor WASM/PWA | `HotelPOS.Web`, `/app` hosting, `/api/auth/web/*`, WASM packages gone; Android untouched | AUTOMATED TEST VERIFIED |
| 3 Security | committed token cache removed; hub station subscriptions permission-gated; off-LAN `http` refused; realtime resync after hub loss; build enforcement fixed; CI workflow written; an independent review found and I fixed 4 further issues | AUTOMATED TEST VERIFIED (CI not run) |
| 4 Design system | existing system audited against §8; kitchen distance sizing added | IMPLEMENTED, not visually verified |
| 5 Windows adaptive UI | audit across 13 sizes (1024×768 → 4K/200 %); 2 unreachable-control defects fixed (Order Overview buttons, Cashier Payment pane) | AUTOMATED TEST VERIFIED |
| 6 Android adaptive UI | headless-browser audit, 8 pages × 11 viewports × light/dark; 3 overflow defects fixed | AUTOMATED TEST VERIFIED (no device) |
| 7 Workflows | requirement→test map; 6 new stock-rule tests | AUTOMATED TEST VERIFIED |
| 8 Concurrency/finance | 7 000 random bills reconcile to the paisa; 14-way stock race never oversells | AUTOMATED TEST VERIFIED |
| 9 Regression | see `14` | AUTOMATED TEST VERIFIED |
| 10 Installer / APK / hardware / UAT | **builds skipped by instruction**; UAT sheet written; hardware BLOCKED | NOT STARTED (builds), BLOCKED (hardware) |

## Release gates (master prompt §14.8)
| Gate | State |
|---|---|
| Required projects build | Desktop, Api, Client.Shared, Android (Debug) build; **Release/APK/installers not built** |
| No unresolved critical/high release blockers | None known in code. Open owner decisions below |
| Full automated regression on the release commit | PASS (14) — on a Debug build, one PC |
| No high/critical production dependency advisories | PASS (only a Moderate test-only AngleSharp) |
| Database migrations verified | **No schema change** in this effort; migrations not re-verified on a clean database beyond the test suites that create fresh databases |
| Database backup and restore verified | **NOT VERIFIED** (Scenario H exercises a `pg_dump` backup on this PC; no restore drill) |
| Concurrent operations | PARTLY (in-process races only) |
| Financial reconciliation | PASS in automated scenarios; no real-money/bank/UPI gateway test |
| Windows installers verified | **NOT BUILT** |
| Android APK verified on physical devices | **NOT BUILT / NO DEVICE** |
| Physical thermal printer verified | **BLOCKED — no printer** |
| Offline and reconnection scenarios | automated only; no real network drop |
| UAT sign-off | **NOT OBTAINED** (sheet ready) |

## Open items that need you
1. **Inventory units (DEC-1):** the system counts 1 per portion sold (your earlier choice); the prompt asked for conversion by unit. Large change — decide if wanted.
2. **Sold-out + tracking off (DEC-2):** currently stays sold out until the kitchen flips availability.
3. **Collapsible desktop sidebar:** prompt asks for it, you chose fixed width in an earlier phase.
4. **JWT signing key:** rotate only if the committed (expired) tokens came from a real deployment's key. `.tokcache.json` is still in git history.
5. **Local-network rule:** single-label and `.local/.lan` names count as local (a hostile network could answer them); tighten to private IPs only if you want. Cleartext on the LAN is allowed by design.
6. `docs/ops/12-portions-release.md` disagrees with a test about the Excel import's portions column.

## Known limits of this evidence
- Desktop rendering test is load-sensitive (3-minute limit); run on an idle PC.
- Layout checks cover page content, not the Android app chrome, a real WebView or a real display.
- Waiting list and order transfer have one test each; no soak test; no second terminal.

## Totals (details in 06, 12, 13)
- Issues registered: see `06_MASTER_ISSUE_REGISTER.md` (security, layout, test-infrastructure, decisions). All code defects found were fixed; the remaining items are decisions, documentation and hardware verification.
- Files vs `main` (excluding `.chatgpt`): 14 added, 52 modified, 22 deleted, 1 renamed; 9 commits so far plus the final Phase 9/10 commit.
- Database migrations: none added.
- Features preserved: everything outside the removed browser client; every existing test kept except the 6 browser-cookie tests and the 4 `/app`-shell cases, replaced by tests that assert those routes are gone.
- Deployment artefacts: none built in this effort.
