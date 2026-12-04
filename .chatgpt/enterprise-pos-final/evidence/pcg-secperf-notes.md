# Code-completion wave: SECURITY, PERF, REALTIME (agent c-secperf; code only, no tests written or run)

Branch `feature/c-secperf` (worktree `HotelPOS-c-secperf`), from `e865c0a`. No migration, no push, no secret touched, SEC-010 stays a runbook.
Everything below is **Coded (untested)**. Whole solution built with 0 errors at the end (see "Build").

## Commits
See `git log e865c0a..feature/c-secperf`; one commit per block: (1) permission-based handler checks, (2) device claim check + enrol race + hub secret, (3) Desktop role checks, (4) Dependabot, (5) perf (settings snapshot, GetMyTables, GetTableMap, LoadTest), (6) realtime (builder auto lookup, KDS/Stock polling, SafetyPoller), (7) this note.

## Gaps closed (now "Coded (untested)")
Phase 12 / SEC-003 (rest of it)
- SEC-003 handler checks: every handler-internal `IsInRole(Roles.X)` in `HotelPOS.Application` is gone except `UserAdministration` line 28 (only an Admin may touch an Admin account: a role identity rule, not a capability; kept on purpose). New `Features/Security/StaffScope.cs` holds the shared rules (`IsWaiterOnly`, `IsBillingManager`, `IsDesk`, `IsPrintSupervisor`).
  Mapping (default seeds reproduce the old answer): `OrderSteps.IsWaiterOnly` / `BillSteps.IsWaiterOnly` = `orders.create` and not `orders.edit.any` and not `billing.operate`; `ManagerApprovals.IsManager` (bill claim override, combine, release, withdraw) = `billing.void`; `PrintDocuments.IsDesk` and `BillLetterHelper.IsPrivilegedViewer` = `billing.operate`; `CompletePrint`, `PrintLog`, `GetPrintFailures` manager check = `audit.view`; `PickupPolicy` = `kitchen.pickup` and (`orders.edit.any` or owner); `RecallKitchenTicket` approval exemption = `ApprovalRules.CallerMayAct(Void)` (= `billing.void`); `includeInactive` guards: menu items/categories/modifier groups = `menu.manage`, table map/sections = `tables.manage`; `GetMyTables` role terms dropped (already covered by `orders.create`).
- SEC-003 approval rules: `ApprovalRules.MayApproveAsync` Admin shortcut removed (Admin's permission rows decide, as SEC-007 intends); an action with no own permission (discount over the cashier limit) needs `billing.discounts.manage` (Manager, Admin) instead of the role names.
- SEC-003 Desktop view-model role checks: `DashboardViewModel` (IsManagerView = `reports.view`, ShowDevices = `devices.manage`, HasAuditAccess = `audit.view`), `ShiftBarViewModel` (`shift.operate`), `ExpensesViewModel` (`expenses.view` / `expenses.manage`), `BillDetailViewModel._isManager` (`billing.void`), `CashierWorkspaceViewModel.Destinations` (`CanTakePayment` = `billing.operate`, `CanOpenShift` = `shift.operate`).
- SEC-001(a) mandatory `device_id`: `AccessEnforcementMiddleware` refuses (401 `DEVICE_NOT_ENROLLED`) any API or `/hubs` request whose token has no `device_id` claim while `Security.DeviceCredentialsEnforced` is true; exempt: `/api/auth/**`, `/api/system/info`, and a `devices.manage` holder from loopback (same exception as the login gate). The default stays `false`, so nothing changes until the owner flips it.
- SEC-001 enrol race: `DeviceCredentials.TryEnrolAsync` claims the secret with one conditional `UPDATE ... WHERE SecretHash IS NULL`; the loser gets `DEVICE_SECRET_INVALID` (audit reason `DeviceEnrolRace`). Used by `DeviceLoginGate` and `RegisterDevice`. A not-yet-saved new device is set on the entity (unique name index serialises two first inserts).
- SEC-001 hub: Desktop `RealtimeClient` sends `X-Device-Secret` (DPAPI store, optional ctor arg so tests still compile); `RestaurantHub.OnConnectedAsync` verifies it when present for an enrolled device (mismatch: abort). A missing header is still accepted (Android does not send it yet).
- SEC-012: `.github/dependabot.yml` (NuGet under `Restaurant_Pos`, GitHub Actions; weekly; grouped; PRs only).

Phase 16
- PERF-005 settings reads: `ISettingSnapshot` (Application) implemented by `AppDbContext`: the whole Settings table is read once per context (request or background iteration) and dropped when that context saves a `Setting`. `SettingReader.SettingAsync` uses it, falls back to a query for doubles. No cross-request cache (a second process or a test writing the table through another context is seen on the next scope).
- GetMyTables: orders are loaded without Items/Modifiers; the unbilled amount is summed in SQL for the waiter's own orders only (same figure as `Order.ApproxSubtotal`).
- GetTableMap duplicate join rows: `MergedTables` no longer in the joined include (it multiplied rows by chair count); loaded by a second query and fixed up by EF. The two queries are now tracked (handler never saves, scope is the request). No Relational reference needed.
- LoadTest reads `Server-Timing` (`total;dur`, `db;dur`) and prints/serialises `ServerP95` and `DbP95` per step (needs the API in Development; absent header = no change).
- PERF-001 gap-free invoice number path untouched.

Phase 17
- Desktop order builder: a draft restored with an unconfirmed key asks `GetByKey` once; found = pending cleared, draft deleted, cart cleared, toast, navigate (never auto-billing; not found / offline = nothing changes, key kept).
- Desktop Kitchen Stock page marked `ISafetyPolled` (shell reloads every 15 s hub down / 60 s up). Desktop KDS timer reloads every 15 s while the hub is not connected (was 60 s only).
- New `Client.Shared/Services/SafetyPoller.cs` (15 s tick, request every tick when the hub is down, every 4th when up) for Android pages to adopt.

## Gaps not reached / left for others
- Android TableDetails / OrderBuilder / Home safety timers: they are page code (c-android). Adopt `SafetyPoller`: `_poller = new SafetyPoller(() => Realtime.Status == WebConnectionStatus.Connected, ScheduleRefresh);` in `OnInitializedAsync`, `_poller.Dispose()` in `Dispose`.
- Android shared realtime client must send `X-Device-Secret` (`PosHeaders.DeviceSecret`) from the secure store: `HotelPOS.Client.Shared/Services/WebRealtimeClient.cs` + `ISecureTokenStore.GetDeviceCredentialAsync` (c-android). Once it does, the hub can require the header in enforced mode.
- Need owner decisions, not done: flipping `Security.DeviceCredentialsEnforced`; BD rows listed in 32; `kitchen.monitor`; approval-token entity binding for non-bill actions; SEC-010 rotation.
- Phase 16 not done: Desktop incremental patching/virtualisation, Android persistent menu cache, tile downsizing, `pg_stat_activity` in LoadTest, cross-request settings cache, shortening the PERF-001 lock window further.
- Phase 12 not done: bill capabilities in clients, line-level capability buttons, kitchen station audiences by permission, Desktop UI for `HasSecret` / Reset secret / the enforcement setting (c-desktop), Android secret UI.
- Phase 17 not done: Android Home page timer (page), per-entity ordering, multi-instance sequence.

## Schema needs
None. (No new column, index, permission or setting; every check reuses existing permissions.)

## API / contract changes (for 28)
- New header constant `PosHeaders.DeviceSecret = "X-Device-Secret"` (hub handshake only).
- New 401 `DEVICE_NOT_ENROLLED` for tokens without a device claim on API/hub when enforcement is on (existing code, existing status).
- `DEVICE_SECRET_INVALID` also returned to the loser of a concurrent enrolment (login and `POST api/devices`).
- Hub: a wrong `X-Device-Secret` closes the connection.
- No route added, so `authorization-matrix.txt` is unchanged. No DTO change. LoadTest JSON `StepResult` gains optional `ServerP95`, `DbP95` (append-only).
- Behaviour: custom roles now pass the handler-internal checks by permission (see mapping); `GetTableMap` and `GetMyTables` return the same data.

## Rulings (Ruling: what - why - cost if wrong)
- Ruling: reuse existing permissions for the role-name checks instead of new ones (`billing.void` for "bill manager", `audit.view` for print supervisor, `menu.manage` / `tables.manage` for inactive lists) - new permissions would need seeder grants and Roles-screen labels owned by other agents, and the default seeds give the identical answer - cost if wrong: a custom role holding e.g. `billing.void` also overrides held bills; split into a dedicated permission later (one line in `StaffScope`).
- Ruling: `RecallKitchenTicket` approval exemption now follows `billing.void`, so Admin (who holds it) is exempt too, where before only the Manager role was - same rule as every other approval ("holders of the action's permission act unasked") - cost if wrong: Admin recalls a ready ticket without a second approval when the recall-approval setting is on.
- Ruling: Desktop `CanOpenShift` (the quick "Open shift" link) follows `shift.operate`, so a Manager sees it too (it was Cashier-only); the server already lets a Manager open a shift - cost if wrong: one extra link for managers.
- Ruling: hub secret check is verify-when-present, not require - Android does not send it yet and enforcement would otherwise cut its realtime - cost if wrong: a stolen token plus its device id can connect without the secret until Android sends it and the hub is changed to require it.
- Ruling: device-claim check uses the setting read through the request's settings snapshot (one query per deviceless request only) - avoids a new cache with its own invalidation - cost if wrong: one cheap query per deviceless request in transition mode.
- Ruling: settings snapshot is per context, not per process - a process-wide TTL cache would show a stale value to tests and to a restore-while-running - cost if wrong: still one settings query per request (instead of one per key), not zero.
- Ruling: `GetTableMap` queries became tracked rather than split (`AsSplitQuery` needs the Relational package in Application) - cost if wrong: higher memory on a very large floor map; swap for a projection later.
- Ruling: builder auto-lookup only finishes a FOUND order and never auto-clears a not-found key (as Android) - cost if wrong: waiter taps "Check status" once.

## Tests expected to break (not touched)
- Any test that builds a custom role or token with only a role claim and expects a handler-internal rule by role name (Application: `OrderTests`/`BillingTests` waiter-vs-cashier ownership, `PickupPolicy`, print-failure visibility, approval tests that approve as Admin without the permission row) - the doubles' `ICurrentUser.HasPermission` must now return the real permission set; a double whose `HasPermission` is "true for Admin only by role" fails.
- Tests asserting `ApprovalRules.MayApproveAsync` returns true for an Admin user with no seeded `RolePermissions` rows.
- `DeviceLoginGate` / `RegisterDevice` tests that use a mocked `IAppDbContext` without a relational provider: `ExecuteUpdateAsync` needs a real provider (the in-memory provider throws).
- Hub tests that connect with an enrolled device and an arbitrary `X-Device-Secret`.
- Desktop `DashboardViewModel`, `ShiftBarViewModel`, `ExpensesViewModel`, `BillDetailViewModel`, `CashierWorkspaceViewModel` tests that give the session roles only (no permissions): the visible panels/buttons now follow permissions. `KitchenDisplayViewModel` tests that count reloads while the fake realtime is Disconnected. `RealtimeClient` ctor gained an optional argument (source compatible).
- Application tests that count settings queries or change a setting through a second context in the same scope and read it again.

## Merge hot spots
- `OrderBuilderViewModel.cs` (+36 lines: `AutoCheckPendingKeyAsync` and one call after `RestoreAsync`) and the five Desktop view-model role lines (Dashboard, ShiftBar, Expenses, BillDetail, CashierWorkspace.Destinations) overlap c-desktop UI work: take theirs and re-apply the one-line permission checks listed above.
- `KitchenStockViewModel.cs` (class declaration line), `KitchenDisplayViewModel.cs` (one condition in `RunTimerAsync`), `RealtimeClient.cs` (ctor + header block).
- Server: `AccessEnforcementMiddleware.cs`, `RestaurantHub.OnConnectedAsync`, `DeviceCredentials.cs`, `DeviceLoginGate.cs`, `RegisterDevice.cs`, `SettingReader.cs`, `AppDbContext.cs` (+ `ISettingSnapshot`), `GetMyTables.cs`, `GetTableMap.cs`, `ApprovalRules.cs`, `PickupPolicy.cs`, `OrderSteps.cs`, `BillSteps.cs`, `ManagerApprovals.cs`, `PrintDocuments.cs` (c-server edits Application handlers for Phases 8-11: expect small overlaps in OrderSteps, BillSteps, PrintDocuments, ManagerApprovals).
- Desktop files touched in total: `Modules/Billing/BillDetailViewModel.cs`, `Modules/Billing/CashierWorkspaceViewModel.Destinations.cs`, `Modules/Cash/ShiftBarViewModel.cs`, `Modules/Dashboard/DashboardViewModel.cs`, `Modules/Expenses/ExpensesViewModel.cs`, `Modules/Orders/OrderBuilderViewModel.cs`, `Modules/Kitchen/KitchenStockViewModel.cs`, `Modules/Kitchen/KitchenDisplayViewModel.cs`, `Services/Realtime/RealtimeClient.cs`.
