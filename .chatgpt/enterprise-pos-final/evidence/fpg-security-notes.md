# Final gap closure: SECURITY (agent fpg-security)

Branch `fpg/security` (worktree `HotelPOS-fpg-security`), from `751edf8`. No push, merge, amend, history rewrite, GitHub setting change, rotation, installer/APK build or non-test database touched. **No secret value appears in this file** (token findings are masked: first 4 characters + length). Shared docs 03, 07, 28, 31, 32, 33, 38, 39 not edited.

## Commits (oldest first)
| Hash | What |
|---|---|
| `497b92e` | Device secret verified on every HTTP call and on the hub handshake (same rule), Desktop + Android/shared HTTP clients send it, credential readiness view |
| `b101755` | Test: Phase48 migration keeps existing device rows usable |
| `67f1df6` | Test: kitchen pickup ownership + manager override audit |
| `ed6f3cc` | Test: scan of every ILogger call for sensitive values |
| `2d3f05c` | Test: Android release trusts system CAs only; LAN cleartext exception documented |
| (this note) | docs |

## 1. Device credentials on every channel

What was found
- Hub handshake: Desktop `RealtimeClient` and Android/shared `WebRealtimeClient` both already send `X-Device-Id` + `X-Device-Secret` (pcg2 closed that). The hub checked the secret only when present.
- HTTP: **neither client sent the secret on API calls.** Desktop `AuthDelegatingHandler` sent `X-Device-Id` only; Client.Shared `WebApiClient` (Android) sent neither header. The server never verified a secret on HTTP: after sign-in a device-claim token worked with no secret, so a stolen token plus the device id was enough for the API even in enforced mode.
- Server enforced mode checked only "a device claim exists" (SEC-001a); nothing about the secret, and a reset terminal's old access token kept working until it expired.

Fix (`497b92e`)
- `AccessEnforcementMiddleware.CheckDeviceCredentialAsync` runs for `/api/**` (except `/api/auth/**`, `/api/system/info`) and `/hubs` (negotiate and transport requests), so both channels share one rule:
  - transition mode (default, `Security.DeviceCredentialsEnforced=false`): a presented secret must match (else 401 `DEVICE_SECRET_INVALID`); a missing secret is allowed; a terminal with no secret (legacy row) is allowed;
  - enforced mode: an enrolled terminal must present its secret (missing or wrong = 401 `DEVICE_SECRET_INVALID`); a terminal with no secret (legacy, or reset by an administrator) = 401 `DEVICE_NOT_ENROLLED`.
  - The device row is read only when a secret was presented or enforcement is on (primary-key lookup, no cache to invalidate; the settings read reuses the per-request snapshot).
- Desktop `AuthDelegatingHandler` (optional `ISecureStore`) and Client.Shared `WebApiClient` (optional `ISecureTokenStore`) send `X-Device-Id` / `X-Device-Secret` on every authorised call. An unreadable keystore sends neither and the call still goes out.
- **Enforcement is still OFF by default and was not turned on.**
- Readiness view: `GET api/admin/devices/credential-readiness` (`devices.manage`, Admin only; matrix row added). Returns `Enforced`, `ActiveDevices`, `Enrolled`, `NotEnrolled`, `NotEnrolledDevices` (names only), `ReadyToEnforce` (at least one active terminal and all enrolled). Deactivated terminals do not count. Read-only, never changes the setting. No UI yet (API only).

How the owner uses it: sign in as Admin, call the endpoint (or add it to a Desktop screen later); when `ReadyToEnforce` is true and every terminal has been seen signing in with the new build, set `Security.DeviceCredentialsEnforced=true` in Settings. Before that, every terminal must run a build that sends the secret on HTTP (older builds send it only on the hub), otherwise they get 401 after the switch.

## 2. Tests added (all green)
- `DeviceCredentialChannelsApiTests` (9, Api): HTTP transition (wrong refused, right/missing allowed); HTTP enforced (missing/wrong refused, right allowed); legacy terminal without secret (allowed off, 401 `DEVICE_NOT_ENROLLED` on); after admin reset the old secret/token open nothing once enforced; deactivated terminal 403 `DEVICE_DISABLED` on HTTP even with the right secret; hub transition (right and missing connect, wrong refused); hub enforced (right connects, missing/wrong refused); deactivated terminal refused on the hub even with the right secret; readiness view (Admin only, counts, names, deactivated excluded).
- Existing `DeviceSecretApiTests` (enrolment once, secret never listed, wrong/no secret at sign-in, reset + re-enrol, enrol race, enforced sign-in rules) unchanged except one line: the enforced-mode "token with a terminal keeps working" call now sends the secret (the rule it asserted got stricter on purpose; a new test proves the missing-secret refusal).
- `DeviceCredentialHeadersTests` (4, Client): shared client sends id+secret on GET/POST/PDF; no store, empty store or throwing store sends none and the call still goes out.
- `AuthDelegatingHandlerTests` (+2, Desktop): id+secret on every call when enrolled; no secret header when not enrolled.
- `DeviceSecretMigrationTests` (1, Application, own database): migrates to the step before Phase48, registers a terminal, migrates to latest: the row survives, `SecretHash`/`SecretIssuedAt` NULL, not enrolled, and can be enrolled afterwards.
- `KitchenPickupOwnershipApiTests` (4, Api), `SensitiveLoggingScanTests` (1), `TransportSecurityConfigTests` (2): see sections 3 and 4.
- `AuthorizationMatrixTests` snapshot updated for the new route (one added row).

RED then GREEN: the channel tests failed first (6 of 9 failed against the old middleware: wrong secret and missing-when-enforced were accepted, route 404), then passed. Client/Desktop header tests were written before the clients changed (they could not compile until the optional constructor argument existed).

## 3. Review and tests: pickup ownership, logging, TLS
Kitchen pickup (SEC-005 / KIT-003) - rule is `PickupPolicy` (`kitchen.pickup` AND (`orders.edit.any` OR owner)), used by both the per-ticket pickup and the bulk serve. Reviewed, no code defect. Tests: another waiter gets 403 on `POST kitchen/orders/{id}/pickup` and `POST orders/{id}/serve`, the ticket stays Ready and no audit row is written; the owner's pickup is a `WaiterPickup`; a manager's pickup of another waiter's ticket is allowed, shown as `ManagerOverride` in the ticket and written to the audit trail (`KitchenTicket.Completed` with `pickupKind: ManagerOverride`); a manager's bulk serve is audited (`Order.Served`, same kind). Existing tests already covered Kitchen/Admin refusals.

Sensitive logging - `SensitiveLoggingScanTests` parses every `ILogger.Log*` call under `src/` (excluding Migrations): the message placeholders and the argument expressions must not name a password, token, secret, hash, signing key, connection string, authorization/bearer, API key, credential or PIN, and no argument may be a whole `request/command/query/input/dto/body/payload/settings` object. The scan found nothing to fix (log texts mention "wrong password", "approval token issued" etc. but pass only user names, ids, counts and codes). A mutation check (a commented-in `LogInformation(... request.Password ...)`) was caught, then removed. Allow-list (counts only): `TokenCount`, `tokens.Count`, `activeTokens.Count`. Limits: it does not see logs written by third-party code, EF parameter logging (`EnableSensitiveDataLogging` is not used, verify before enabling in a venue), or exception messages.

TLS - HTTP on the staff LAN is by design (`Urls: http://0.0.0.0:5000`, documented in `docs/ops/02-lan-and-firewall.md` section 6); HTTPS is supported by adding a Kestrel HTTPS endpoint (`Kestrel:Endpoints:Https`), HSTS follows it (`HstsTests`); no HTTPS redirect on purpose. Android allows cleartext (LAN exception) and, in release, trusts system CAs only (user CAs debug-only). `TransportSecurityConfigTests` pins that. The API refuses to start outside Development with a missing, short, placeholder or the public development JWT key (`ApiServiceRegistration`).

## 4. Committed secrets investigation (REPORT ONLY, nothing remediated)
Method: `git log --all` (541 commits, all local and remote-tracking branches) with `-G` pickaxe on content and name-status on file names; values read only through masking scripts. Patterns: `.tokcache.json`, JWTs (`eyJ..`), private-key headers, `Password=`, `SigningKey`/`AdminPassword`/`Password` JSON settings, keystore/pfx/p12/jks/pem/key/env file names, Android signing properties, GitHub/AWS/OpenAI/Slack/Google key shapes.

| # | Commit(s) | Path | Kind | Masked | Still valid-looking | In current tree |
|---|---|---|---|---|---|---|
| 1 | added `eb7d866` (2026-11-24), removed `4917f86` (2026-12-01) | `Restaurant_Pos/.tokcache.json` | 7 JWT access tokens (Manager x2, Cashier x2, Waiter, Kitchen, Admin) plus user/permission profile; no refresh tokens | `eyJh...` lengths 549-1196 | All 7 expired 2026-11-24 13:19-13:32 UTC. All 7 verify against the **committed Development signing key** (item 3) | No (git-ignored now; `StaticSecurityChecksTests` blocks JWTs and credential files) |
| 2 | added `c922bd4` (2026-10-07), removed `e2e2595` (2026-10-14) | `appsettings.Development.json`, `appsettings.json`, `tests/Shared/TestPostgres.cs`, `docs/dev-setup.md` | Developer PostgreSQL password in connection strings | `arun...` (len 6) | Unknown: valid only if that password is still used on a PostgreSQL that is reachable | No |
| 3 | added `dc9c53b` (2026-10-07) | `appsettings.Development.json` | Development JWT `SigningKey` (public by design, "DEVELOPMENT ONLY") and dev `AdminPassword` | `DEVE...` (len 61), `Admi...` (len 9) | The key is accepted only when the API runs in Development; Production start refuses it; the installer generates a random key per site (`configure-server.ps1`) | **Yes**, intentionally (dev defaults). Any server running Development mode with this key accepts forged tokens |
| 4 | added `e1051c1` (2026-11-26), removed `b2fedaf` (2026-11-29) | `appsettings.json`, `appsettings.Development.json` | PostgreSQL password in connection strings (a second one) | `jjee...` (len 11) | Unknown, same caveat as item 2 (looks like another developer's local DB password) | No |
| 5 | `281f4e0` (2026-12-02) | `.github/workflows/ci.yml` | CI-only throwaway Postgres password for the service container | `ci-o...` (len 17) | Valid only inside the CI container | Yes (by design, not a real credential) |
| 6 | `30c5978`, `f934209`, `8e58d53` | `configure-server.ps1`, `run-profile.ps1`, sandbox evidence script | `Password=` followed by a PowerShell variable/expression or regex, not a literal | `$(Qu...`, `$($p...`, `***'` | Not secrets | Yes (code) |
| 7 | `35b79cb`, `e6568db`, `07ce27c` | `appsettings.Production.template.json`, `docs/ops/02-lan-and-firewall.md` | `<placeholder>` text | `<gen...`, `<set...`, `<pfx...` | Not secrets | Yes (templates) |

Negative results: no private key (the one `BEGIN PRIVATE KEY` hit is a test assertion string in `LicenseTests.cs`), no `.pfx/.p12/.jks/.keystore/.pem/.key/.env/.snk` file ever committed, no Android keystore or signing password (the publish script prompts for it), no GitHub/AWS/OpenAI/Slack/Google key-shaped strings. The `.chatgpt` docs mention secret setting names only.

Exposure: every commit above is reachable from `origin/main` (and `origin/jeeva`, `origin/ak-dev` for items 2-4), so they are on GitHub. Repository visibility could not be read (`gh` is not signed in here).

Assessment: item 1 is low risk on its own (expired), but combined with item 3 it shows tokens can be forged for any server that runs in Development mode, so make sure no venue server does. Items 2 and 4 are the real residual risk: two developer database passwords in public-or-shared history; rotate them if they are still in use anywhere.

### Recommended remediation (owner to approve; nothing below was done)
1. Rotate: change both PostgreSQL passwords (items 2 and 4) on every machine that used them; confirm no venue server runs `ASPNETCORE_ENVIRONMENT=Development` and that each site has its own random `Jwt:SigningKey` (installer already does this; `docs/ops/13-key-rotation-runbook.md` covers rotation and forced re-login). Rotating the site key invalidates item 1 even for a Development-mode server.
2. Turn on GitHub secret scanning and push protection for the repository (Settings > Code security) and run a one-off scan; add a `gitleaks` step to CI as a second net (the in-repo `StaticSecurityChecksTests` already blocks JWTs, credential files and connection-string passwords in the tree).
3. History cleanup is optional after rotation (the values are dead once rotated). If wanted: take a fresh mirror backup, run `git filter-repo --path Restaurant_Pos/.tokcache.json --invert-paths` and a `--replace-text` file for the two passwords (file kept outside the repo, never committed), force-push all branches in one maintenance window, tell every clone to re-clone, and ask GitHub support to purge cached views. Costs: rewritten hashes break open worktrees/branches (the `fpg/*` branches and every colleague clone), and old forks keep the data. Rotation, not rewriting, is what closes the risk.
4. Optional hardening: move the development database password to user-secrets only (already the documented path), and add `appsettings.Development.json` signing key rotation to the dev setup guide.

## 5. Recommended branch protection / required checks (owner to apply; repository settings were NOT changed)
Settings > Branches > Branch protection rule (or a Ruleset) for `main`:
- Require a pull request before merging: on; required approvals 1 (2 once a second maintainer exists); dismiss stale approvals on new commits: on; require review from Code Owners: on once a `CODEOWNERS` file exists (none today); require approval of the most recent push: on; require conversation resolution: on.
- Require status checks to pass before merging: on; require branches to be up to date: on. Required checks, exactly as named by the CI workflow jobs:
  1. `API, domain, application, shared client (Linux + PostgreSQL)`
  2. `Windows desktop (WPF)`
  3. `Android app build`
- Require linear history: on (optional, matches small commits). Require signed commits: optional.
- Do not allow force pushes: on. Do not allow deletions: on. Restrict who can push to matching branches: owner only. Do not allow bypassing the above settings: on (include administrators).
- Dependabot PRs (`.github/dependabot.yml`) go through the same rule; the required checks run on `pull_request`, which `ci.yml` already triggers.
- Also: Settings > Code security > enable Dependabot alerts, secret scanning and push protection.

## 6. Test runs
Logs: `evidence/fpg-security-api.log` (full Api suite, once), `fpg-security-client.log`, `fpg-security-desktop.log`, `fpg-security-application.log`.
| Suite | Result |
|---|---|
| Api, full, once (`fpg-security-api.log`) | 343 tests: 332 passed, **0 assertion failures**; 11 reported as failed in `KitchenApiTests` and `TableBillLetterChairSeatingTests` only because the class cleanup (`DROP DATABASE`) timed out on the shared PostgreSQL (parallel agents running suites at the same time: "Timeout during reading attempt", 13 cleanup-failure entries, no other error text). Those two classes re-run alone: 11/11 green (`fpg-security-api-rerun-cleanup-classes.log`). |
| New Api tests inside that run | 16 green: `DeviceCredentialChannelsApiTests` 9, `KitchenPickupOwnershipApiTests` 4, `TransportSecurityConfigTests` 2, `SensitiveLoggingScanTests` 1 (+ `DeviceSecretApiTests` 8 and `AuthorizationMatrixTests` still green) |
| Client, full (`fpg-security-client.log`) | 484 passed, 0 failed (includes the 4 new header tests) |
| Desktop, affected (`fpg-security-desktop.log`: AuthTests, AuthDelegatingHandlerTests, DeviceEnrolment, Realtime, ConnectionResilience) | 21 passed, 1 skipped (pre-existing), 0 failed (includes the 2 new tests) |
| Application, affected (`fpg-security-application.log`: MigrationBackfillTests + new `DeviceSecretMigrationTests`) | 17 passed. Two earlier runs (`...-run1/run2-pg-timeouts.log`) failed only on the same PostgreSQL `DROP DATABASE`/fixture timeouts (the migration test itself ran 40+ s under load); the third run was green. |

Environment note: the shared local PostgreSQL was slow while other agents ran suites; the timeouts are infrastructure, not test logic. Nothing was skipped or weakened.

## 7. Rulings (ruling - why - cost if wrong)
1. Deactivated terminal stays **403 `DEVICE_DISABLED`** on HTTP (the brief said 401). Both clients end the session on that exact code (Desktop `AuthDelegatingHandler`, shared `WebAuthState`), existing tests pin it, and 401 would trigger a pointless refresh-and-retry. The hub is refused at negotiate. Cost: none functional; the owner can map it to 401 later with a one-line `ErrorStatusCodes` change plus client updates.
2. The secret travels on every HTTP call - why: the server can then prove the caller is the enrolled terminal on each request, not only at sign-in; it already travels on sign-in and the hub, and the bearer token is equally exposed on the LAN - cost: on a cleartext LAN a sniffer sees it on every request; the answer is to enable HTTPS (supported) before relying on it.
3. Verify-when-present in transition mode, require-when-enforced - why: keeps pre-secret clients working through the rollout (the point of transition mode) while making a wrong secret always fatal - cost: until enforcement is on, a stolen token without the secret still works (the stated transition risk).
4. No credential cache - why: invalidating a cache on reset/enrol/deactivate is another thing to get wrong; the row is read only when needed (secret presented or enforcement on) - cost: one primary-key query per API call from a terminal that sends the secret. Measure with the load test; add a small cache keyed by device id (forget on reset/enrol/activate/deactivate) if it shows.
5. The existing hub `OnConnectedAsync` secret check stays (defence in depth, tests for it exist); the middleware now refuses first at negotiate.
6. Readiness is an API only (no Desktop screen) - why: keeps this wave to security; Desktop Devices already shows `HasSecret` per row - cost: the owner uses the endpoint or the Devices list.
7. The history investigation does not print or store secret values; the signature check of item 1 used the committed development key in memory only and printed a count.

## 8. Not done
- Enforcement not turned on; owner decision after the readiness view shows `ReadyToEnforce`.
- No Desktop/Android UI for the readiness view; no real-device or WPF run of the new headers (unit tests only; the full-stack HTTP/hub behaviour is proven in-process with the real middleware and a SignalR long-polling client, not WebSocket).
- Key rotation, history rewrite, GitHub secret scanning and branch protection: recommendations only.
- Logging scan covers first-party `ILogger` calls only.
- Browser/WebSocket-in-browser hosts cannot set handshake headers; there is no browser host in this solution (Desktop WPF and Android MAUI only).
