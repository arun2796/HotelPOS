# 05 Role / permission matrix and server-side enforcement — source audit

Read-only review @ `6e770eb`. Sources: `Contracts/Security/Permissions.cs` (36 permissions), `Contracts/Security/RolePermissionMap.cs` (defaults `:6-40`, core/locked `:44-57`), `Infrastructure/Persistence/Seed/DbSeeder.cs:129-189` (seeds defaults only for newly created roles; removes `kitchen.operate` from Admin and adds `kitchen.view` to Admin/Manager/Kitchen on every start), `Api/Common/PermissionAuthorization.cs`, `Api/Common/ApiServiceRegistration.cs:179-190` (one policy per permission, fallback = authenticated), `Api/Common/AccessEnforcementMiddleware.cs`, `Api/Hubs/*`.

## 1. Seeded matrix (defaults; ● = granted, ◆ = core, cannot be removed from the system role; Admin also passes every policy by role except `kitchen.operate`, `PermissionAuthorization.cs:44-48`)
| Permission | Admin | Manager | Waiter | Kitchen | Cashier |
|---|---|---|---|---|---|
| users.manage · roles.manage · settings.manage · devices.manage · backup.manage · server.manage | ◆ | – | – | – | – |
| audit.view | ◆ | ● | – | – | – |
| tables.view | ◆ | ◆ | ◆ | ● | ◆ |
| tables.operate | ◆ | ◆ | ● | – | ● |
| tables.manage | ◆ | ● | – | – | – |
| floor.layout.manage | ◆ | – | – | – | – |
| reservations.view · reservations.manage | ◆ | ● | ● | – | ● |
| menu.view | ◆ | ◆ | ◆ | ◆ | ● |
| menu.manage | ◆ | ● | – | – | – |
| menu.availability · stock.adjust | ◆ | ● | – | ● | – |
| orders.create | ◆ | ◆ | ◆ | – | ● |
| orders.edit.any · orders.cancel.any | ◆ | ◆ | – | – | – |
| kitchen.view | ◆ (seeder) | ● | – | ● | – |
| kitchen.operate | **never** (seeder strips, handler refuses) | ● | – | ◆ | – |
| billing.operate | ◆ | ◆ | – | – | ◆ |
| billing.discount | ◆ | ● | – | – | ● |
| billing.void · billing.refund | ◆ | ◆ | – | – | – |
| reports.view | ◆ | ◆ | – | – | – |
| expenses.view · expenses.manage | ◆ | ● | – | – | – |
| shift.operate | ◆ | ● | – | – | ◆ |
| shift.manage · dayend.run · gst.view · import.run | ◆ | ● | – | – | – |
| period.close · license.manage | ◆ | – | – | – | – |

Spec deltas: Manager kitchen = full operate (spec: monitor); no permissions exist for table groups, waiter assignment, exceptions, approval queue, device/printer per-station scope, or "updates".

## 2. Enforcement map
| Concern | Where enforced | State |
|---|---|---|
| Direct API | per-action `[Authorize(Policy=perm)]` + fallback auth | OK for most routes; **~30 actions role-gated instead** (SEC-003) |
| Deep links | API only; desktop `NavigateToAsync` refuses keys not in `NavItems` (`ShellViewModel.cs:174-181`); Android routes `[Authorize]` only | OK (server is the gate) |
| Cross-waiter order edit | `OrderSteps.LoadForChangeAsync/CanModifyAsync` (`OrderSteps.cs:44-55, 173-188`): owner, `orders.edit.any`, or setting "any waiter may edit" | OK; kitchen pickup has no ownership check (SEC-005) |
| Bill ownership | `BillSteps.GetAsync`, `RequestBill`, print (prior SEC-5) | OK (tests exist) |
| Order edit lock | only `AppendOrderItems.cs:84-91` | **advisory elsewhere** (SEC-004) |
| Bill claim lock | `BillWorkflow.cs:85-102`, `ClaimBill.cs:68-94`, expiry service | OK |
| Manager override | `ManagerApprovals.cs:55-90`, `IssueApprovalToken.cs` (single-use 2-min token, `ApprovalTokens.cs:33-54`) | OK; token unbound (SEC-006) |
| Disabled user | `AccessEnforcementMiddleware.cs:35-43` per request (cached), hub refuses at connect (`RestaurantHub.cs:68-75`) | OK |
| Disabled device | middleware `:27-33` **only when the token has a DeviceId claim** | bypassable (SEC-001) |
| Expired session | JWT lifetime 60 min, skew 1 min (`ApiServiceRegistration.cs:140-155`, `appsettings.json:13`) | OK |
| Revoked permission / role change | claims in JWT until expiry; ForceRelogin revokes refresh tokens only | up to 60 min lag (SEC-002) |
| Multi-role users | claims union (`RolePermissionMap.For`); `IsWaiterOnly` role logic (`OrderSteps.cs:34-37`) | OK server-side; Android shell picks one mode (22 doc AND-006) |
| Cross-terminal | device identity = client-supplied name (SEC-001) | weak |
| Station permissions | `JoinStation` requires kitchen.view/operate (`RestaurantHub.cs:120-144`); any station allowed | OK; no per-station assignment |
| Server-provided capabilities | only `OrderDetailDto.CanModify` (`Contracts/Orders/OrderContracts.cs:156`) | clients recompute (SEC-008) |

## 3. SignalR groups and audiences
- Join at connect (`RestaurantHub.cs:77-86`): `role:<name>` per role claim, `user:<id>`, `device:<id>`; `station:<id>` on `JoinStation` (permission-checked) — Kitchen-role connections leave `role:kitchen` while bound to a station (`:140-153`).
- Audiences are role names, never permissions: orders → Kitchen, Cashier, Manager, Admin + owning waiter (`Application/Features/Orders/OrderEvents.cs:13,63`); bills → Cashier/Manager/Admin and Kitchen/… (`Billing/BillEvents.cs:18-19`), bill-request → Cashier/Waiter/Manager/Admin (`:121`); devices, expenses, print failures, day-end reminder → Admin/Manager; table/menu/stock/reservation/floor/period/template/notice → everyone (`RealtimeAudience.All`).
- Consequences: custom roles receive nothing role-targeted; removing `billing.operate` from Cashier still streams bill events; membership is fixed for the connection lifetime (SEC-002, SEC-003).

## 4. Issues

### SEC-001 — Device revocation and terminal limits bypassable: device identity is a client-asserted, optional name · P1
- Evidence: `Application/Features/Auth/Commands/Login.cs:133-155` — licence terminal check and device upsert run only `if (!IsNullOrWhiteSpace(request.DeviceName))`; the device is upserted by name (any name creates a new active device); `AccessEnforcementMiddleware.cs:27-33` checks deactivation only when the token carries `DeviceId`; hub check same (`RestaurantHub.cs:60-66`).
- Reproduction: Admin deactivates terminal `COUNTER-1`. On that PC: (a) POST `/api/auth/login` with valid credentials and no `deviceName` → 200, token without DeviceId → every API call allowed; or (b) change the terminal name in `This Terminal` to `COUNTER-9` → new active device, also skips the licensed terminal count. A stolen staff password works from any LAN machine without a registered device.
- Root cause: devices are not authenticated (no per-device secret/enrolment); DeviceName is optional.
- Fix: device enrolment — admin approves a device once, server issues a device secret (random 256-bit, stored hashed); clients send `X-Device-Id` + HMAC/secret on login; Login refuses unknown/unapproved/disabled devices for all roles (setting to allow "no device" only for Admin on localhost); `DeviceId` claim mandatory and checked by the middleware.
- Verification: API tests `Login_WithoutDevice_Refused`, `Login_WithUnenrolledDeviceName_Refused`, `Login_OnDeactivatedDevice_RenamedClient_Refused`, `TerminalLimit_CannotBeBypassedByOmittingDeviceName`.

### SEC-002 — Permission/role revocation takes up to 60 minutes; hub groups never re-evaluated · P2
- Evidence: permissions/roles are JWT claims (`PermissionAuthorization.cs:50`), token lifetime 60 min (`appsettings.json:13`); `UpdateRolePermissions.cs:97-113` ForceRelogin revokes refresh tokens only; `AccessEnforcementMiddleware` checks active/must-change-password, not a permission version; hub groups assigned once (`RestaurantHub.cs:77-80`).
- Reproduction: remove `expenses.manage` (or `reports.view`) from Manager with ForceRelogin → a manager signed in 5 minutes ago can still POST `/api/expenses` / read reports for ~55 minutes and keeps receiving role-targeted events. (Approver checks for void/refund read permissions at approval time via `ApprovalRules.MayApproveAsync`, so those are less exposed — not re-verified.)
- Fix: `SecurityStamp` (int) on User and Role; JWT carries `stamp` = hash(user stamp, role stamps); middleware compares via `IUserAccessCache` (already invalidated by admin actions) → 401 `SESSION_STALE`; role/permission edit bumps stamps and calls `ConnectionTracker` to abort that user's hub connections (the tracker already aborts on device deactivation).
- Verification: `RolePermissionTests.EditWithForceRelogin_InvalidatesExistingAccessToken`, `HubTests.PermissionChange_ClosesConnection`.

### SEC-003 — Mixed model: ~30 endpoints and all realtime audiences use role names, not permissions · P2
- Evidence: `BillingControllers.cs:36` (GET bill, `DeskAndWaiters`), `:131-143` (`Managers`), `:159-171` (`Admin`); `KitchenController.cs:15-17,32,53,58`; `PrintController.cs:16-89` (KOT/invoice/desk readers); `OrdersController.cs:19,134` (request bill/bill); `MenuControllers.cs:224-265` (Admin); audiences §3. Clients gate the same features by permission (`Desktop/Services/Navigation/ModuleRegistry.cs:172-215`).
- Reproduction: create custom role "Captain" with `orders.create`, `billing.operate` → can bill via policy routes but GET `/api/bills/{id}` and print routes return 403 and no order/bill events arrive; conversely removing `billing.operate` from Cashier leaves print/invoice routes open.
- Root cause: Phase 9 permissions added on top of Phase 2 role gates.
- Fix: introduce permissions `bills.view`, `print.kot`, `print.invoice`, `kitchen.pickup`, `billing.setup.manage`, `menu.stations.manage`; replace every `Roles=` with policies; hub joins `perm:<permission>` groups from claims at connect; `RealtimeAudience.ForPermissions(...)`; keep role groups only for UI routing.
- Verification: extend `AuthorizationMatrixTests` with a custom-role row; static test `NoRoleBasedAuthorizeAttributes` (reflection over controllers: no `AuthorizeAttribute.Roles`).

### SEC-004 — Order edit lock enforced only on append · P2
- Evidence: lock checked in `AppendOrderItems.cs:84-91` only; `UpdateOrder`, `CancelOrderItem`, `SubmitOrder`, `TransferOrder`, `SplitOrder`, `MergeOrders`, `MoveOrder`, `CancelOrder` do not reference `LockedByUserId` (grep of `Features/Orders`); `AcquireOrderLock` TTL 5 min (`OrderLockCommands.cs:18,43-55`); also `DateTime.UtcNow` instead of `IClock` (`AppendOrderItems.cs:87`).
- Reproduction: waiter A opens order #12 (lock acquired, Android shows read-only banner to others, `OrderBuilderPage.razor:46`); waiter B with "any waiter may edit" on calls PUT `/api/orders/12/items` or POST `/cancel` → succeeds while A is editing; A's next append conflicts or silently diverges.
- Fix: `OrderSteps.EnsureNotLockedByOther(order)` called from `LoadForChangeAsync` (single choke point) with manager override (`orders.edit.any`) audited; use `IClock`.
- Verification: `OrderLockTests.UpdateItems_ByOtherWaiter_WhileLocked_Returns423`, `...Manager_Overrides_AndIsAudited`.

### SEC-005 — Any waiter can complete/pick up any waiter's kitchen ticket · P2
- Evidence: `KitchenController.cs:53-60` (`Roles = Manager,Waiter`); `CompleteKitchenTicket.cs:27-38` checks role only, no `order.WaiterId` / any-waiter setting (contrast `OrderSteps.CanModifyAsync`); GET ticket open to all waiters (`KitchenController.cs:32`).
- Reproduction: waiter B POSTs `/api/kitchen/orders/{A's ticket}/pickup` → ticket Completed, A's "ready" alert cleared, food may go to the wrong table.
- Fix: load ticket's order, apply `OrderSteps.IsOwnerAsync` (owner or any-waiter setting or manager); move to `kitchen.pickup` permission (SEC-003).
- Verification: `KitchenTests.Pickup_ByAnotherWaiter_Forbidden`, `...AllowedWhenAnyWaiterSettingOn`.

### SEC-006 — Approval tokens unbound to requester/bill; anonymous approval endpoint enables manager lockout · P3
- Evidence: `AuthController.cs:21` `[AllowAnonymous]`; token keyed only by action type (`ApprovalTokens.cs:33-54`, issued `IssueApprovalToken.cs:94-101`); wrong passwords count to the approver's lockout (`IssueApprovalToken.cs:75-79`), rate limit per username exists (`LoginRateLimitingMiddleware.cs:126`).
- Reproduction: any LAN client POSTs `/api/auth/approval` with `approverUsername=manager1` and wrong passwords → manager1 locked out of login and approvals mid-service.
- Fix: require authentication on `/api/auth/approval`; bind token to requesting user + device + entity id; separate approval-failure counter that does not lock interactive login.
- Verification: `ApprovalTests.Anonymous_Refused`, `Token_UsedByOtherUser_Refused`, `ApprovalFailures_DoNotLockLogin`.

### SEC-007 — Admin passes every policy by role, so permission edits on Admin are meaningless · P3
- Evidence: `PermissionAuthorization.cs:44-48`; desktop mirrors it (`ModuleRegistry.cs:211`); Admin core = all (`RolePermissionMap.cs:46`). Intended, but it makes the Roles screen misleading for Admin and blocks a "restricted admin".
- Fix: drop the role bypass; rely on seeded claims (Admin already holds all but `kitchen.operate`).
- Verification: `AuthorizationMatrixTests` unchanged for default Admin.

### SEC-008 — No server-provided action capabilities; clients recompute rules · P3
- Evidence: only `OrderDetailDto.CanModify`; desktop kitchen read-only computed client-side (`KitchenDisplayViewModel.cs:344-349`), Android mode from permissions (`ShellMode.cs:20-28`), lock banner from `LockedByWaiterName` (`OrderBuilderPage.razor:526`).
- Fix: `Actions: string[]` on `OrderDetailDto`, `BillDetailDto`, `KitchenTicketDto`, `TableDto` computed by the same handler rules (owner, lock, claim, status, permission); `GET /api/me/capabilities` for navigation; both clients render buttons from `Actions`.
- Verification: contract tests asserting `Actions` equals the set of commands that succeed for 5 seeded roles on a fixture order/bill/ticket.

## 5. Proposed design
Single permission model end-to-end: permissions (+ new ones in SEC-003) → policies on every action → `Actions[]` on DTOs → hub `perm:` groups → client nav/buttons from capabilities. Security stamp for instant revocation, enrolled devices for terminal identity, approvals bound to requester and entity. Manager "monitor" = new `kitchen.monitor` (view, no operate) if the owner wants managers read-only.
