# Phase 12 notes - roles, permissions, security (code only, no tests written or run)

Branch `feature/p12` (worktree `HotelPOS-p12`), from `870d982` (Phases 1-11). Whole solution builds with 0 errors (WPF BG1002 avoided by deleting `Desktop/obj/Debug` first).
No EF migration was created. No key or secret was rotated or written. SEC-010 is a runbook only.

## Commits
| Commit | What |
|---|---|
| 7021b49 | SEC-002 / SEC-007: permission + role claims replaced per request from `UserAccessCache` (30 s TTL, busted on role/user-role change), hub groups re-evaluated, Admin role bypass removed |
| 9163dff | SEC-003 role-name gates -> permissions + `perm:` hub audiences; SEC-006 bound approval tokens; SEC-001 device secret, enrolment, admin reset |
| see `git log` | SEC-008 capabilities endpoints + clients; SEC-001 enrolment refinement (login contracts, secret stores); SEC-012 + SEC-011 (CI scan, Android network config, LAN cleartext doc); SEC-010 runbook; merge of d36be2f (Phases 1-11 + migration Phase43, clean, no conflicts) |

## IDs now "Coded (untested)"
SEC-001, SEC-002, SEC-003, SEC-006, SEC-007, SEC-008, SEC-010 (runbook prepared, NOT executed - owner approval required), SEC-011, SEC-012.
Not touched: SEC-004 (Fixed in Phase 6), SEC-005 (Phase 8), SEC-013 (Phase 21).
Honest scope per ID:
- SEC-001: server side complete (secret, hash, enrolment, id+secret login, disabled device refused whatever the name, admin reset, licence count by device row). "DeviceId claim mandatory + middleware" is NOT added (a deviceless token only exists in transition mode or for a loopback admin in enforced mode). Browser clients: none exist in this repo (Android uses the token transport).
- SEC-002: claims refreshed per request; hub `perm:` / `role:` / station groups re-evaluated for open connections on role-permission or user-role change. Hub methods read permissions from the cache. Existing handlers that call `IsInRole(...)` see the refreshed role claims too.
- SEC-003: every `[Authorize(Roles=...)]` in `HotelPOS.Api` is gone (grep proves it); realtime audiences use permissions except the kitchen station routing (see Gaps). ~30 handler-internal `IsInRole(Roles.X)` checks (OrderSteps.IsWaiterOnly, BillSteps, PickupPolicy, PrintDocuments, ApprovalRules...) remain: they are ownership/visibility rules, not endpoint gates; listed as a gap.
- SEC-007: Admin has no policy bypass in `PermissionAuthorizationHandler`, `HttpCurrentUser.HasPermission`, `ModuleRegistry.ForUser`, `RolePermissions.ForRolesAsync`, `RoleMapping`, hub kitchen-board check. Admin gets its permissions as seeded rows (seeder adds every missing non-`NotForAdmin` permission on every start).
- SEC-008: both endpoints, contract strings, Android table page and Desktop table-details view-model render order buttons from them (local rule is the fallback). Bill capabilities endpoint exists but NO client uses it yet (Gap).

## Schema needing a migration (integrator; suggested name `Phase412_Security`, to be created AFTER `Phase43_Phases7to11`, which this branch now contains; its snapshot does not yet hold the two Devices columns)
1. `Devices.SecretHash varchar(64) NULL` (SHA-256 hex of the device secret).
2. `Devices.SecretIssuedAt timestamp with time zone NULL`.
   Backfill: none. Existing rows stay NULL = "not enrolled" (transition: they keep signing in by name until their client asks to enrol).
3. Seed, no migration: `DbSeeder` adds setting `Security.DeviceCredentialsEnforced` (Bool, `false`, not public) and, on the first start with this build, grants the eight new permissions (below) to the default roles that held the old role gate (only while no role holds the permission yet) and to Admin (always). **Data note:** `RolePermissions` rows are inserted by the seeder on startup, not by the migration. Because Admin no longer bypasses, an Admin that has not been through one seeder start has fewer permissions: always run the seeder (the API does it at startup).
Configuration in `IdentityConfigurations.cs` (DeviceConfiguration) already maps the two columns.

## New permissions (append-only; `Permissions.AddedInPhase12`)
`bills.view`, `print.kot`, `print.invoice`, `kitchen.pickup` (also in `NotForAdmin`: Admin never holds it, as before), `billing.setup.manage`, `billing.discounts.manage`, `menu.stations.manage`, `waiter.workspace`.
Defaults reproduce the old role sets exactly, so `authorization-matrix.txt` letters did not change:

| Permission | Replaces | Default holders |
|---|---|---|
| bills.view | GET api/billing/{id} (Admin/Manager/Cashier/Waiter) | Admin, Manager, Waiter, Cashier |
| print.kot | KOT document/copies/PDF/amendment (Admin/Manager/Kitchen/Waiter) | Admin, Manager, Waiter, Kitchen |
| print.invoice | invoice document/copies/PDF (Admin/Manager/Cashier/Waiter) | Admin, Manager, Waiter, Cashier |
| kitchen.pickup | kitchen complete/pickup and orders/serve (Manager/Waiter) | Manager, Waiter (never Admin) |
| billing.setup.manage | payment methods, taxes (Admin) | Admin |
| billing.discounts.manage | discount definitions (Admin/Manager) | Admin, Manager |
| menu.stations.manage | preparation stations (Admin) | Admin |
| waiter.workspace | api/waiter/* (Admin/Manager/Waiter) | Admin, Manager, Waiter |
Other gates now use existing permissions: cashier workspace, print receipts/reprints -> `billing.operate`; request-bill -> `orders.create`; kitchen ticket read -> new "any of" policy `kitchen.view | kitchen.pickup`.
The Desktop Roles screen got labels for all eight plus the already-missing `kitchen.handover` and `kitchen.recall` (a permission without a label is stripped from a role on save).

## API / contract / event changes (for doc 28)
New routes (appended to `authorization-matrix.txt`):
- `GET api/orders/{id}/capabilities` (any signed-in role; waiter sees only orders they may read) -> `CapabilitiesDto { EntityType, EntityId, Actions[] }`.
- `GET api/bills/{id}/capabilities` (`bills.view`).
- `POST api/admin/devices/{id}/reset-secret` (`devices.manage`).
Changed routes:
- `POST api/auth/approval` is now `[Authorize]` (was anonymous). Body gains optional `EntityId`; response echoes it. The token is bound to the requester, the requester's terminal and (when given) the entity. A token for entity A is rejected, without being spent, for entity B; a different requester or terminal is rejected the same way. Old clients that send no `EntityId` still get a requester+terminal-bound token valid for any entity of that action.
- `POST api/auth/login`: request gains `DeviceId`, `DeviceSecret`, `EnrolDevice`; response gains `DeviceSecret` (shown once). `POST api/devices` request gains `EnrolDevice`; `DeviceDto` gains `HasSecret`, `DeviceSecret`.
- Authorization: see the permission table; Admin no longer passes by role.
New error codes (append-only): `DEVICE_SECRET_INVALID` (401), `DEVICE_NOT_ENROLLED` (401). `DEVICE_DISABLED` stays 403 (both clients key off the code and 403 handling); the owner brief said 401 - see Rulings.
New audit actions: `Device.Enrolled`, `Device.SecretReset`.
Realtime: no new event. `RealtimeAudience` gains `Permissions` / `ForPermissions(...)`; hub joins one `perm:<permission>` group per permission (and still `role:<name>` for UI routing). Audiences moved from role names to permissions: bills (billing.operate; kitchen.view+billing.operate for order watchers; billing.operate+orders.create for bill request), orders (kitchen.view+billing.operate), tables (tables.operate), expenses (expenses.view), devices (devices.manage), day-end reminder (dayend.run), printed/print-failed (audit.view), order-ready/uncollected floor audience (kitchen.pickup+kitchen.handover). Managers no longer receive device presence events (they hold no `devices.manage`); Admin no longer receives OrderReady (never held pickup).
Settings: `Security.DeviceCredentialsEnforced` (Bool, default false). Not shown on the Desktop Settings page (Gap); change it with `PUT api/admin/settings`.
Behaviour:
- Per request, `AccessEnforcementMiddleware` (now BEFORE `UseAuthorization`) replaces the token's `perm` and `role` claims with the cached current ones. Cache TTL 30 s; dropped at once by `UpdateRolePermissions`, `UpdateUser` (role change), `SetUserActive`, password commands.
- Wrong approver passwords no longer count towards the approver's LOGIN lockout; they feed an in-memory approval-failure counter (same thresholds as login settings) that only pauses approvals for that username (returns ACCOUNT_LOCKED on the approval call).
- Device login rules: id+secret identify an enrolled terminal (name ignored); an enrolled terminal logging in by name only is refused; a terminal without a secret is enrolled only when its client sends `EnrolDevice` (Phase 12 clients always do; the secret is stored in DPAPI on Desktop and Keystore-backed SecureStorage on Android). Enforced mode: login without a terminal refused (loopback administrator excepted); enrolment only while a `devices.manage` user signs in. Admin "reset secret" clears the hash, revokes the device's refresh tokens and closes its hub connections.
- Android release builds no longer trust user-installed CAs (debug builds do); cleartext stays allowed (documented LAN exception).

## Files touched (other phases also edit controllers/events: keep merges additive)
Controllers (edits are one-attribute-per-action; `OrdersController` lost two const lines and two attribute lines): `BillingControllers`, `CashierWorkspaceController`, `KitchenController`, `MenuControllers`, `OrdersController`, `PrintController`, `WaiterController`, `AdminDevicesController` (+1 action), `AuthController` (1 attribute). New: `CapabilitiesControllers.cs`.
Realtime audiences (1-line each): `BillEvents`, `OrderEvents`, `TableEvents`, `DayEndReminder`, `ActivateDevice`, `DeactivateDevice`, `UpdateDevice`, `CreateExpense`, `UpdateExpense`, `VoidExpense`, `PrintLog`, `KitchenSync` (floor audience only), `RestaurantHub` (rewritten kitchen-board check, tracked group joins, ctor + 1 field), `SignalRRealtimeNotifier` (+1 line), `ConnectionTracker` (+group tracking), `HubGroups` (+1), `IRealtimeNotifier.cs`.
Auth/security: `AccessEnforcementMiddleware`, `PermissionAuthorization`, `HttpCurrentUser`, `Program.cs` (middleware order), `ApiServiceRegistration` (policies + notifier), `UserAccessCache`, `UserAccessResolver` (new), `RolePermissions`, `RoleMapping`, `UpdateRolePermissions`, `UpdateUser`, `DbSeeder`, `Login`, `DeviceLoginGate` (new), `DeviceCredentials` (new), `DeviceRegistry`, `RegisterDevice`, `ResetDeviceSecret` (new), `Device` (domain), `IdentityConfigurations`, `ApprovalTokens`, `ManagerApprovals`, `IssueApprovalToken`, `RecordApprovalRejection`, six bill commands (`entityId:` argument only), `OrderSteps` (+1 method), `Capabilities`/`GetCapabilities` (new), contracts (`AuthContracts`, `DeviceContracts`, `ErrorCodes`, `SettingsContracts`, `Permissions`, `RolePermissionMap`, `CapabilityContracts` new, `AppErrors`, `AuditActions`, `ErrorStatusCodes`).
Clients: Desktop `LoginViewModel`, `Approvals`, `BillDetailViewModel`/`ClosedBillsViewModel` (entity id argument), `BillingSetupViewModel`, `ModuleRegistry`, `RolesViewModel`, `OrdersApi`, `TableDetailsViewModel`; Client.Shared `TableDetailsPage.razor`, `HomePage.razor`, `PrintKotButton.razor`, `WaiterApi`, `ClientHost` (`ISecureTokenStore` default members), `SessionTransports`; Android `MauiHostServices`, `network_security_config.xml`, `AndroidManifest.xml`.
CI/docs: `.github/workflows/ci.yml`, `scripts/ci/vulnerability-scan.sh`, `docs/ops/02-lan-and-firewall.md`, `docs/ops/09-android-app.md`, `docs/ops/13-key-rotation-runbook.md` (new).

## Rulings (Ruling: what - why - cost if wrong)
- Ruling: eight new permissions instead of the six named in the plan - every old role gate must map to a permission without changing who passes (discounts A+M, waiter workspace A+M+W, kitchen ticket read = kitchen staff + waiters) - cost if wrong: two extra rows on the Roles screen; merge them later.
- Ruling: Admin permissions are ordinary DB rows kept complete by the seeder; `RolePermissions.ForRolesAsync` reads rows for every role - the plan says "by seed, not by role bypass" - cost if wrong: an Admin whose rows are missing (DB restored without a seeder run) loses endpoints until the API restarts once.
- Ruling: `AccessEnforcementMiddleware` moved before `UseAuthorization` so the policies see current claims - the only way to make SEC-002 apply to `[Authorize(Policy)]` - cost if wrong: a deactivated user now gets 403 account-disabled instead of 403 forbidden on a route they could not call anyway.
- Ruling: JWT claims are overwritten per request (cache 30 s) instead of a stamp/version in the token - the plan names `UserAccessCache` explicitly and a stamp needs a column - cost if wrong: up to 30 s of lag on a second server process (single-server product, so none today).
- Ruling: device credential rollout is a Transition default (`Security.DeviceCredentialsEnforced=false`): deviceless login and legacy name-only terminals still work until clients enrol; enforcement is one setting - the brief asks for a documented transition and the load-test/old clients have no secret - cost if wrong: until the owner flips the setting, an attacker with a password can still sign in without a terminal (SEC-001(a) stays open in transition). Turn it on after every terminal signed in once.
- Ruling: enrolment is trust-on-first-use by a Phase 12 client (`EnrolDevice`), admin-only in enforced mode - the plan says "on first registration server returns DeviceSecret" - cost if wrong: in transition, whoever signs in first from a legacy device row gets its secret; the legitimate terminal is then refused until an administrator resets it.
- Ruling: `DEVICE_DISABLED` stays 403 and the two new device codes are 401 - clients already branch on `DEVICE_DISABLED`/403 - cost if wrong: a script expecting 401 for a disabled device sees 403.
- Ruling: approval tokens bind requester + terminal always, entity only when the caller names one (bill actions on Desktop) - old clients and non-bill actions (shift, day, kitchen) keep working - cost if wrong: a token for a non-bill action is still reusable on another entity of that type within its 2 minutes by the same requester on the same terminal.
- Ruling: approval failures are counted in memory (restart clears) instead of new User columns - no schema change allowed this phase - cost if wrong: a restart resets an approval pause; the login lockout is unaffected.
- Ruling: kitchen station audiences (`KitchenAudiences`, uncollected-ticket reminder) stay role-named (Kitchen/Manager/Admin) - they route tickets to station screens and the plan allows role groups for UI routing; the hub still refuses `JoinStation` without kitchen permissions - cost if wrong: a custom role with `kitchen.view` receives station tickets only if it also has a Kitchen/Manager/Admin role; fix by adding a `kitchen.view` audience to `KitchenAudiences` (one line).
- Ruling: device presence / print-failure / expense / day-end audiences map to `devices.manage` / `audit.view` / `expenses.view` / `dayend.run`; docs 05/38 name no permission for them - cost if wrong: Manager no longer sees device presence toasts (rows to propose below).
- Ruling: Android release does not trust user CAs; cleartext stays - the plan says "debug-only"; Android config cannot express "LAN only" - cost if wrong: a site that installed the root CA on phones and used `https://<server>:5001` must use HTTP :5000 or an APK with the CA embedded (documented in docs/ops 02 and 09).
- Ruling: `/api/auth/approval` requires sign-in (any role) - the requester must be known to bind the token - cost if wrong: a locked-out terminal cannot request an approval (it must sign in first).
- Ruling: capabilities are approximations of the command rules (state + permission + ownership + lock + claim, not per line item) and the clients keep their local rule as a fallback when the call fails - cost if wrong: a button shows that the server then refuses (409/403 as before); never the reverse for the wired buttons except the three noted in Gaps.

## Proposed rows for doc 38 (owner to decide; not applied)
- BD-?? Device credentials: when to set `Security.DeviceCredentialsEnforced=true` (proposal: after one go-live week, when Administration -> Devices shows every terminal "enrolled").
- BD-?? Should Manager keep device presence toasts? (needs a `devices.view` permission) - proposal: no.
- BD-?? Should `kitchen.monitor` (view-only kitchen for Manager, 05 doc section 5) exist? Not added.
- BD-?? Approval tokens for shift/day/kitchen actions: bind to the shift/day/ticket id as well? (code supports it; only bill call sites pass the id today).

## Existing tests expected to break (not touched, per the code-only rule)
- `HotelPOS.Api.Tests/SecurityApiTests.cs` (about lines 173-231 and 581): call `POST /api/auth/approval` anonymously and expect 200/409; it is now 401 without a token. Also its lockout expectations: wrong approval passwords no longer lock the approver's login (they pause approvals; code ACCOUNT_LOCKED on the approval call only).
- `HotelPOS.Application.Tests/Auth/AuthTests.cs` and `Billing/BillingTests.cs`: any test that expects `LoginFailures`/lockout from a wrong approval password, or that builds `ApprovalTokens` entries without requester (still works) - check the lockout ones.
- Any test (Api or Application) that logs in repeatedly with a DeviceName AND passes `EnrolDevice=true` or a device secret - none exists; tests send neither, so they keep working in transition mode.
- `HotelPOS.Api.Tests/AuthorizationMatrixTests` snapshot: new lines appended (4); if the test generates a different order the snapshot needs a re-sort only.
- Hub tests that assert audience by role names (`AuthAndPipelineTests`, `HubTests`, `Application.Tests/Support/TestDoubles.cs` recorders, `BillingTests`, `DayEndReminderTests`, `PrintLogTests`): they may assert `audience.Roles`; audiences are now in `audience.Permissions`.
- Tests that mint an Admin token with only the Admin role claim and no `perm` claims (none found by grep, but the Admin role bypass is gone): such a token now gets the user's DB permissions per request, so it works for seeded Admin users.
- `Desktop.Tests` that construct `LoginViewModel` directly (none found) need the new `ISecureStore` argument; tests of `ModuleRegistry.ForUser` that pass only roles=Admin and no permissions now expect no admin modules.
- Existing role-seeding tests that assert Admin's `RolePermissions` count equals `Permissions.All` minus `NotForAdmin` - count is now 8 higher by design (still matches the formula).

## Gaps (not done)
- Bill capabilities are not consumed by any client; Desktop bill buttons stay state-based (their staleness handling is per command, so wiring caps there needs a refresh after every command). Android bill section likewise. Order caps drive 6 buttons on Android and Desktop table details; the line-level cancel/amend buttons keep their local rules.
- `Security.DeviceCredentialsEnforced` has no Desktop Settings control and the Devices screen does not show `HasSecret` or a "Reset secret" button (API ready: `POST api/admin/devices/{id}/reset-secret`).
- Enforced mode does not add a mandatory `device_id` claim check to the middleware.
- Handler-internal role checks (`IsWaiterOnly`, `IsManager`, `PickupPolicy`, `PrintDocuments.IsDesk`, `CompletePrint`, `ApprovalRules.MayApproveAsync` Admin shortcut, list `includeInactive` guards) still use role names; the Desktop still has several role checks (`DashboardViewModel`, `ShiftBarViewModel`, `ExpensesViewModel`, `BillDetailViewModel._isManager`, `CashierWorkspaceViewModel`).
- Android: `RealtimeClient` is unchanged (it does not send the device secret; the hub trusts the access token's device claim).
- Race: two concurrent first sign-ins on one legacy row both enrol; the second secret wins and the first client is refused until reset.
- SEC-010: runbook only. History purge and key rotation need the owner.
- SEC-012: scan covers every project in the three CI jobs (script `scripts/ci/vulnerability-scan.sh`); not run here (CI only). Dependabot/auto-update not added.
- No unit, API, hub or contract tests written (code-only mode); Phase 19 must cover: device secret flows, approval binding, claim refresh within 30 s, hub group move, capabilities for 5 roles x fixture order/bill, `NoRoleBasedAuthorizeAttributes` reflection test.

## Likely merge conflicts
- `RestaurantHub.cs`, `SignalRRealtimeNotifier.cs`, `IRealtimeNotifier.cs`, `ConnectionTracker.cs`, `OrderEvents.cs`, `BillEvents.cs`, `KitchenSync.cs` with Phase 17 (realtime envelope/sequence): keep both - this phase only adds the `Permissions` audience list, group tracking and one `Permission(...)` helper.
- `OrdersController.cs`, `KitchenController.cs`, `BillingControllers.cs`, `PrintController.cs`, `ReportsController.cs` (untouched) with Phases 16/18: attribute-only hunks.
- `PrintLog.cs` with Phase 18 (printing): two audience lines.
- `Login.cs`, `AuthContracts.cs`, `DeviceContracts.cs`, `DbSeeder.cs` (default settings list, one line + a seeder block), `Permissions.cs`, `RolePermissionMap.cs`, `RolesViewModel.cs`, `ErrorCodes.cs`, `AuditActions.cs`, `SettingsContracts.cs` with any phase appending to the same lists (append-only conflicts).
- `TableDetailsViewModel.cs` / `TableDetailsPage.razor` with Phase 14/15 (shell/responsive): only the six `ShowX` properties, one field and one load call.
- `ci.yml` with any CI edit.
