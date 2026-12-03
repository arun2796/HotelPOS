# Phase 8 notes - Kitchen, KOT, pickup, KOT printing (code-only, untested)

Branch `feature/p8` (worktree `HotelPOS-p8`), merged with Phase 7 (`555684a`). Build only: no tests written or run, no EF migration created.
Whole solution (`HotelPOS.sln`, includes the five test projects) builds with 0 errors.

## Commits (oldest first)
- a19003e foundations: permissions, settings, contracts, amendment entities, ticket header snapshot
- c7e016e pickup policy, recall with reason, counter handover (KIT-003/004/005, SEC-005)
- 555684a merge of `feature/enterprise-restaurant-pos-final` (Phase 7)
- c1e3d57 serve with ticket ids + pickup policy, item amendments with CANCEL/AMEND slips (KIT-003, ORD-006/007, KIT-006)
- 9444c73 print: pending KOT feed, auto-print claim, original/duplicate rule, CANCEL/AMEND slip documents + PDF + ESC/POS, uncollected reminder service, authorization-matrix lines
- 7a2288a Android/shared UI: KDS recall with reason, counter handover, card fields, 60 s reload, waiter amend sheet, notifications
- 0a6f9dd Desktop UI: KDS recall/handover/card fields, table-details amend/reduce/note, KOT catch-up + slip auto-print, notifications
- (next commit) this note

## Coded (untested)
- KIT-003 / SEC-005: `ServeOrderCommand` takes optional `TicketIds` and uses `PickupPolicy` (waiter who owns the order, or Manager; never Admin/Cashier/Kitchen). Route also `[Authorize(Roles = Manager,Waiter)]`. Both clients send ready ticket ids and hide Serve/Confirm pickup for other roles.
- KIT-004 / BD-05: `POST api/kitchen/orders/{id}/handover` (`kitchen.handover`, setting `Kitchen.AllowCounterHandover`), `PickupKind.CounterHandover`, `KitchenOrder.CollectedBy`, event `KitchenTicketHandedOver`. UI: "Hand over" button on the KDS card (Android + desktop) for takeaway/delivery Ready tickets, "Collected by" optional.
- KIT-005: recall needs `kitchen.recall` + reason (+ manager approval when `Kitchen.RecallNeedsApproval`), event `KitchenTicketRecalled` to the waiter + managers, audit with reason, `RecallCount/LastRecallReason`. UI: reason sheet/dialog on both clients; waiter gets a bell entry with the reason.
- KIT-006 / ORD-006 / ORD-007: `POST api/orders/{id}/items/{itemId}/amend` (Cancel, QtyReduce, NoteFix, ModifierFix), `KitchenVoidTicket` + `KitchenOrderAmendment` rows, stock restored for New/Accepted, written off for Preparing/Ready (BD-21). UI: Android "Change" sheet on the order lines; desktop "Make fewer", "Change note" buttons and cancel of a started dish through the amend route with manager approval dialog.
- KIT-007: Manager and Admin receive `KitchenTicketCreated/Updated` (`KitchenAudiences`); Admin stays read-only.
- RT-005: Android KDS reloads every 60 s while connected and every 30 s tick while not connected (poll fallback), plus a reload on the four new kitchen events.
- KIT-008: KDS card shows KOT number, batch, bill letter, chairs, cook time, "now at", Delayed (`Kitchen.DelayMinutes`=15), "Changed n x"; uncollected Ready food re-pings waiter + managers (+ cashiers for counter food) every `Kitchen.PickupReminderMinutes`=5 via `UncollectedTicketReminderService` (60 s) -> `KitchenTicketUncollected`; bell entries on both clients.
- KIT-010: ticket header (`TableLabelAtCreate`, `ChairsLabelAtCreate`, `WaiterNameAtCreate`) frozen at creation; KDS, KOT print and PDF use it and add "now at T07" when the order moved.
- PRN-001: `GET api/print/kot/pending` (`kitchen.view`); `ReserveCopyRequest.AutoPrint` claim (409 when another terminal printed or holds an automatic copy within 2 min); desktop `KotAutoPrinter` catches up on start, on every reconnect and every 60 s, and prints CANCEL/AMEND slips on `KitchenTicketAmended`.
- PRN-002: `PrintLogEntry.OriginalFlag` decided at reserve time: the first copy with no Printed (or in-flight) copy before it is the original, so a failed first send no longer makes the real first copy a DUPLICATE.
- PRN-005: `PrintDocumentType.KotAmendment = 4`; `GET api/print/kot-amendment/{voidTicketId}` (+ `.pdf`, `/copies`); slip text shared in `Contracts/Print/KotAmendmentText.cs` (PDF, ESC/POS, screens).

## Schema changes NEEDING A MIGRATION (suggested name `Phase4x_KitchenKot`, integrator picks the number)
New table `KitchenVoidTickets` (BaseEntity columns Id identity PK, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy):
- `KitchenOrderId` int NOT NULL FK -> `KitchenOrders` (Restrict), `PreparationStationId` int NOT NULL FK -> `PreparationStations` (Restrict), `SlipNumber` varchar(50) NOT NULL, `IsCancel` bool NOT NULL.
- Indexes: unique `(SlipNumber)`, `(KitchenOrderId)`, `(PreparationStationId, CreatedAt)`.

New table `KitchenOrderAmendments` (BaseEntity columns):
- `KitchenVoidTicketId` int NOT NULL FK -> `KitchenVoidTickets` (Cascade), `KitchenOrderId` int NOT NULL, `OrderItemId` int NOT NULL, `ItemName` varchar(200) NOT NULL, `Kind` int NOT NULL, `OldQuantity` int NOT NULL, `NewQuantity` int NOT NULL, `OldNote` varchar(500) NULL, `NewNote` varchar(500) NULL, `Reason` varchar(300) NULL, `WasteRecorded` bool NOT NULL, `ApprovedBy` int NULL.
- Check constraint `CK_KitchenOrderAmendments_Kind` (Kind in 1..4); indexes `(KitchenOrderId)`, `(OrderItemId)`.

`KitchenOrders` new columns: `TableLabelAtCreate` varchar(60) NULL, `ChairsLabelAtCreate` varchar(120) NULL, `WaiterNameAtCreate` varchar(120) NULL, `RecallCount` int NOT NULL DEFAULT 0, `LastRecallReason` varchar(300) NULL, `LastRecalledAt` timestamptz NULL, `UncollectedNotifiedAt` timestamptz NULL, `CollectedBy` varchar(120) NULL. (`PickupKind` already exists from Phase 3.)

`PrintLogs` new columns: `OriginalFlag` bool NULL, `IsAutoPrint` bool NOT NULL DEFAULT false. Suggested index `(DocumentType, DocumentId, IsAutoPrint)` for the claim lookup (not in the model yet; add in the migration if wanted).

Backfill SQL (open tickets only; completed tickets keep NULL and fall back to live data, which is the old behaviour):
```sql
UPDATE "KitchenOrders" k SET "WaiterNameAtCreate" = u."DisplayName"
FROM "Orders" o JOIN "Users" u ON u."Id" = o."WaiterId"
WHERE o."Id" = k."OrderId" AND k."WaiterNameAtCreate" IS NULL AND k."Status" IN (1,2,3,4);
UPDATE "KitchenOrders" k SET "TableLabelAtCreate" = t."Code"
FROM "Orders" o JOIN "Tables" t ON t."Id" = o."TableId"
WHERE o."Id" = k."OrderId" AND k."TableLabelAtCreate" IS NULL AND k."Status" IN (1,2,3,4);
-- RecallCount and IsAutoPrint need no backfill (defaults); OriginalFlag stays NULL for old rows (copy number decides).
```
No data migration for seeded settings/permissions: `DbSeeder` adds `Kitchen.DelayMinutes`, `Kitchen.PickupReminderMinutes`, `Kitchen.AllowCounterHandover`, `Kitchen.RecallNeedsApproval` and grants `kitchen.handover` / `kitchen.recall` to the default roles once (only when no role holds the permission yet); it also removes all three NotForAdmin permissions from Admin.

## API / contract / event changes (for doc 28)
- New routes: `POST api/kitchen/orders/{id}/handover`, `POST api/orders/{id}/items/{itemId}/amend`, `GET api/print/kot/pending`, `GET api/print/kot-amendment/{voidTicketId}` (+ `.pdf`, `POST .../copies`). Changed: `POST api/kitchen/orders/{id}/recall` (optional body `RecallRequest`; no body = legacy reason, policy now `kitchen.recall`), `POST api/orders/{id}/serve` (optional body `ServeOrderRequest`, roles Manager/Waiter only), `ReserveCopyRequest.AutoPrint`.
- Permissions: `kitchen.handover` (Manager, Cashier), `kitchen.recall` (Manager, Kitchen); both in `Permissions.NotForAdmin` with `kitchen.operate`.
- DTOs: `KitchenTicketDto` + `BillLetter, ChairsLabel, NowAtTableCode, PrepSeconds, IsDelayed, AmendmentCount`; `KitchenTicketDocument` + `NowAtTableCode, SlipKind, SlipNumber, AmendmentLines`; `PendingKotDto`, `KotAmendmentLine`, `AmendItemRequest`, `HandoverRequest`, `RecallRequest`, `ServeOrderRequest`, `KitchenAmendmentDto`; enum `AmendKind`, `PrintDocumentType.KotAmendment = 4`.
- Events: `KitchenTicketRecalled`, `KitchenTicketAmended`, `KitchenTicketHandedOver`, `KitchenTicketUncollected`; order event `ItemAmended`. `NotificationKind` appended `TicketRecalled, TicketUncollected, TicketAmended`.
- Clients: `IKitchenApi.RecallAsync/HandoverAsync`, `IOrdersApi.ServeAsync(ids)/AmendItemAsync`, `IPrintApi.GetKotAmendmentAsync/GetPendingKotsAsync`, `IDocumentPrinter.PrintAsync(..., autoPrint)`; Client.Shared `KitchenApi.RecallAsync/HandoverAsync`, `WaiterApi.ServeAsync(ids)/AmendItemAsync`.
- `tests/HotelPOS.Api.Tests/authorization-matrix.txt`: 7 lines added (handover, amend, kot-amendment x3, kot/pending), serve changed from `AMW-C` to `-MW--`. Verify with `AuthorizationMatrixTests`.

## State-machine changes (for doc 07)
- Ready -> Preparing (recall): needs reason; manager approval optional by setting; notifies waiter.
- Ready -> Completed has three authorisations: waiter pickup (`WaiterPickup`), manager (`ManagerOverride`), counter handover for non-dine-in (`CounterHandover`, new command). `/serve` follows the same pickup rule.
- Amendments never change ticket status; a ticket whose last open line is cancelled through amend follows the existing ticket recompute. A Ready ticket can have a line cancelled/reduced (written off), but notes/options cannot change once Ready.

## Rulings
- Ruling: recall with no body (old clients) is accepted and audited with a fixed legacy reason - keeps old clients working - cost if wrong: a few recalls without a real reason until clients update; remove the fallback after one release.
- Ruling: `kitchen.recall` and `kitchen.handover` are never implied for Admin (same as `kitchen.operate`); Kitchen gets recall but not handover, Cashier gets handover but not recall - BD-05 and the read-only Admin rule - cost if wrong: grant in Roles screen.
- Ruling: a waiter cancelling a dish already Preparing/Ready goes through the amend route and needs a manager approval (desktop dialog); Android shows the server's refusal because it has no approval sheet - BD-21 + BD-17 (no payments/approvals on Android) - cost: waiter must walk to the desktop for that case.
- Ruling: the "Delayed" flag (`Kitchen.DelayMinutes`) is a badge separate from the warn/late colours (`Kitchen.WarnMinutes/LateMinutes`); on Android `IsLate` also counts a delayed ticket for the Delayed KPI/filter - cost: two thresholds to explain.
- Ruling: uncollected reminder repeats every `PickupReminderMinutes` until pickup/recall (no cap) - matches "escalation" wording - cost: nagging on a forgotten ticket; set the setting to 0 to stop.
- Ruling: auto-print claim window 2 min (`PrintLog.InFlightWindow`) and pending feed look-back 6 h - stops a restarted PC reprinting yesterday's paper - cost: a ticket missed for more than 6 h is not auto-printed (manual print still works).
- Ruling: CANCEL/AMEND slips print on the terminal's kitchen printer profile (no separate profile) - cost: one more row in the printer screen if a separate slip printer is wanted.
- Ruling: the desktop Hand over button lives on the KDS card (needs the KDS panel); cashier counter handover from the cashier workspace is Phase 9 work against the ready API - cost: until then only a Manager (or a Cashier opening the KDS) can hand over.

## Existing tests likely to break
- Api: `AuthorizationMatrixTests` (matrix edited by hand); tests where a non-owning waiter, Cashier or Admin calls `/serve` (now 403) - the helpers in `Support/ApiScenario.cs` use the owning waiter; `KitchenApiTests`/`KitchenMonitoringAndPickupApiTests` recall cases (policy `kitchen.recall`, Waiter never had it); Print tests that check the copy label of a second copy after an unreported first copy (original now depends on Printed/in-flight copies); seed/role tests that count permissions or settings.
- Application: `ServeOrderCommand` tests run as a user without Waiter/Manager role (now refused); `KitchenSync`/`TicketFactory` tests that construct tickets (header snapshot needs `Users` and chairs lookups); `RecallKitchenTicketCommand(int)` kept as a constructor, so old calls still compile.
- Desktop: `PrintQueueTests` for `KotAutoPrinter` (`PrintAsync` is now called with `autoPrint: true`, and a pending-feed catch-up starts when an `IPrintApi` is supplied); `KitchenDisplayViewModelTests` that invoke `RecallCommand` (needs an `IDialogService`; null does nothing); `TableDetailsViewModelTests` for `CanCancel` on Preparing/Ready lines and `ShowServe`; `ScreenRenderingTests` (new bindings on `KitchenDisplayView.xaml` and `TableDetailsView.xaml`).
- Client (bUnit): `KitchenBoardTests`/`KitchenRulesTests` expecting a Recall button for every kitchen user (now needs `kitchen.recall`) and the exact card text; `WaiterScreensTests` (Serve button only for Waiter/Manager, new Change button); notification tests that count `NotificationKind` values.

## Possible merge conflicts
- `Desktop/Modules/Tables/TableDetailsViewModel.cs`, `TableDetailsView.xaml`, `Services/Api/OrdersApi.cs` (Phases 9/10/11 touch the same order/bill commands), `Client.Shared/Pages/Waiter/TableDetailsPage.razor` and `HomePage.razor` (Phase 7 edits), `Services/NotificationRouter.cs` (both clients), `Contracts/Realtime/NotificationKind.cs` (enum append: other phases may also append, keep the numeric order consistent), `tests/HotelPOS.Api.Tests/authorization-matrix.txt` (keep sorted), `DbSeeder.cs` settings list.

## Gaps
- No tests written or run; no device/screenshot check of any new screen (KDS cards, reason sheets, amend sheet, slip printing on real paper).
- RT-008 (station-bound screen joining all stations briefly after reconnect) not coded: needs the hub `stationId` query parameter change in `RestaurantHub`/both realtime clients.
- Not coded: PRN-003 per-target queues, PRN-004 printer status probe, PRN-006 cash drawer, reprint reason for KOT (`ReprintRequest` still skips KOT), KIT-009 legacy `Accepted` cleanup, KIT-001/KIT-002 are Phase 3/5 items.
- Android has no manager-approval sheet, so a waiter cannot cancel/reduce a dish already cooking there (server message is shown). Android `TicketDetailPane` and desktop Completed list do not show the pickup kind or amendments history; the Android Picked strip shows the pickup kind in text only.
- Cashier handover UI in the Cashier workspace (Phase 9) and Manager monitoring screens for the new events are not built.
- Uncollected reminder is server-wide (no per-station filter) and not shown as a flash on the KDS card, only as a bell entry and a reload.
- Slip numbers `-X1/-A1` come from the committed Phase 8 foundation; the unique index on `SlipNumber` relies on the per-ticket counter being race free under the ticket row version.
