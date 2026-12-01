# Database & API Changelog

## EF Core Migrations Added

1. **`20261130100859_Phase33_BillRequestKeys`**
   - Table `Bills`: added nullable `RequestKey` (`uuid`) and `RequestSplitBySeat` (`boolean`).
   - Added filtered unique index `IX_Bills_RequestKey` (`"RequestKey" IS NOT NULL`) for idempotent bill-request recovery.
2. **`20261130164239_Phase34_ShiftReconciliationAndTableChairs`** *(subsumed `Phase34_ShiftReconciliation`)*
   - Table `CashShifts`: added nullable `numeric(18,2)` columns `UpiReconciledAmount`, `CardReconciledAmount`, `UpiVariance`, `CardVariance`.
   - Table `Tables`: added `SortOrder` (`integer`, default `0`); seeded Section `"AC"` with `A` (4), `B` (5), `C` (6), `D` (4) active and `E`–`H` inactive (`4` each); seeded `SettingKeys.ReservationGraceMinutes = "15"`.
   - Added tables `Chairs` (`TableId`, `Number`, `Status`, `RowVersion`), `OrderChairs` (`OrderId`, `ChairId`, `IsActive`, `AssignedAtUtc`, `ReleasedAtUtc`), `TableJoins` (`PrimaryTableId`, `ParentOrderId`, `TableIdsCsv`, `IsActive`, `JoinedAtUtc`, `UnjoinedAtUtc`), and `WaitlistEntries`.
   - Updated `Orders` (`LockedByUserId`, `LockedByWaiterName`, `LockedAtUtc`), `OrderItems` (`ChairId`), `Reservations` (`ChairNumbersCsv`); dropped unique constraint on `IX_Orders_TableId_Active` for multi-party chair orders and added partial unique index `IX_OrderChairs_ChairId_Active` (`"IsActive" = TRUE`).
   - Added PostgreSQL backfill SQL creating `1..Capacity` `Chairs` and migrating legacy open `SeatCode` items to `Chairs`/`OrderChairs`.

## API & Authorization Changes

### New Endpoints
- `GET /api/tables/my` — Returns `WaiterTablesOverviewDto` for the authenticated waiter's active tables (`TablesView`).
- `GET /api/tables/overview` — Returns `TableOrderOverviewDto` with server-calculated totals (`TablesView`).
- `POST /api/orders/{id:int}/transfer` — Transfers active order ownership to another waiter (`OrdersEditAny` / authorized flow).
- `POST /api/kitchen/orders/{id:int}/pickup` — Waiter/Manager pickup confirmation (`Ready -> Completed`, `Roles.Waiter`/`Roles.Manager` enforced).

### Updated Endpoints & Middleware
- `GET /api/kitchen/orders` & `GET /api/kitchen/orders/completed` — Now authorized via `Permissions.KitchenView` (allowing Admin read-only monitoring without `Permissions.KitchenOperate`).
- `POST /api/kitchen/orders/{id:int}/complete` — Restricted to `Roles.Waiter` / `Roles.Manager` (Kitchen and Admin return `403 Forbidden`).
- `POST /api/kitchen/orders/{id:int}/accept`, `/start`, `/ready` — Idempotent on same-target retries.
- `POST /api/orders/{id:int}/request-bill` — Extracts `Idempotency-Key` header into `RequestBillCommand.RequestKey` for persistent recovery and payload-mismatch (`splitBySeat`) rejection (`IdempotencyKeyReused`).
- `IdempotencyMiddleware` — Includes `context.Request.QueryString` in the stored route key so query variants (e.g., `?splitBySeat=true` vs `false`) do not collide.
- `POST /api/shifts/{id:int}/close`, `/force-close`, `/handover` — Accept optional `UpiReconciledAmount` and `CardReconciledAmount` and compute `UpiVariance` / `CardVariance`.
- `GET /api/shifts/{id:int}/x-report`, `GET /api/shifts`, `GET /api/shifts/current`, `GET /api/day-end/precheck` — Return Cash/UPI/Card/Other collections, refunds, net totals, and reconciliation variances.
- `Roles.Admin` & `HttpCurrentUser` / `PermissionAuthorization` — Excluded `Permissions.KitchenOperate` from Admin role and Admin bypass.
- `POST /api/tables/{id:int}/orders`, `POST /api/tables/join`, `POST /api/tables/unjoin` — Chair-party order creation and persistent multi-table join/unjoin (blocking unjoin while orders remain open; emitting `ChairStatusChanged` & `TableJoined`).
- `POST /api/orders/{id:int}/chairs`, `/split`, `/merge`, `/move`, `/lock`, `/unlock`, `/bill` — Per-order chair assignment, `ByChair`/`SelectedItems`/`EqualShare` order splitting, order merge/move with `AuditLog`, order edit locking, and `/bill` alias.
- `GET/POST /api/reservations/waitlist`, `POST /api/reservations/waitlist/{id:int}/seat`, `/cancel`, `POST /api/reservations/auto-release` — Waiting list management and grace-time auto-release (`ReservationAutoReleaseService`).
- `GET /api/reports/floor-performance` & `GET /api/reports/staff/waiters` — Added `AverageTurnoverMinutes`, `AverageTimeToServeMinutes`, `RevenuePerChair`, and `AverageSpendPerGuest`.
