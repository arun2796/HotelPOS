# 14 — Kitchen / KOT / Printing workflow audit

Read-only source audit, 2026-12-02, branch `feature/enterprise-restaurant-pos-final` (HEAD 6e770eb). Paths are relative to `Restaurant_Pos/src` unless they start with `tests/`. Nothing was built or run. Completion claims in earlier docs were not taken on trust; every finding below was checked against the code.

---

## (a) Current implementation

### a.1 Ticket state machine (as implemented)

`KitchenOrderStatus` (Contracts/Enums/KitchenOrderStatus.cs): `New=1, Accepted=2, Preparing=3, Ready=4, Completed=5, Cancelled=6`. **There is no `Picked` status.** `Completed` stands in for "picked", and the UI labels it "Picked".

Allowed transitions (`Domain/Kitchen/KitchenOrder.cs:12-20`):

| From → To | Domain method | Command / endpoint | Who (server) |
|---|---|---|---|
| New → Accepted | `Accept` :69 | `POST api/kitchen/orders/{id}/accept`, `AcceptKitchenTicketCommand` | policy `kitchen.operate` (Kitchen, Manager; Admin explicitly excluded `PermissionAuthorization.cs:21-29`, `RolePermissionMap.cs:8`) |
| New/Accepted → Preparing | `Start` :76 (stamps Accepted* when New) | `POST …/start` | kitchen.operate |
| Preparing → Ready | `MarkReady` :88 | `POST …/ready` | kitchen.operate |
| Ready → Preparing (recall) | `Recall` :95 | `POST …/recall` (no reason, no approval) | kitchen.operate |
| Ready → Completed ("Picked") | `Complete` :106 | `POST …/complete` and `…/pickup` (same command) | `[Authorize(Roles="Manager,Waiter")]` `KitchenController.cs:17,52-60` + handler role check `CompleteKitchenTicket.cs:27-31`. No check that the waiter owns the order |
| Ready → Completed (bulk) | `Complete` | `POST api/orders/{id}/serve`, `ServeOrderCommand` `Orders/Commands/ServeOrder.cs:16-19,47-58` | policy `orders.create`: Waiter, Cashier, Manager **and Admin** |
| any open → Completed (bypasses the state machine) | `CloseOnSettle` :114-124 | bill settle, `Billing/BillWorkflow.cs:205-209` | cashier settling the bill |
| New/Accepted/Preparing/Ready → Cancelled | `Cancel` :126, `CancelItem` :142 | `CancelOrder`, `CancelOrderItem`, **`MergeOrders`** `Orders/Commands/MergeOrders.cs:110-117` | orders.create (+ approval rules in CancelOrderItem) |

Shared mechanics are in `Features/Kitchen/KitchenTickets.cs:91-140`. `ChangeIdempotentAsync` answers 200 when the ticket is already at the target status, so a double tap is safe. A `DomainException` becomes `InvalidState`. `RowVersion` gives `Concurrency`. Each change writes an audit entry and recomputes the order and table status (`KitchenSync.Recompute` :36-51 → `OrderStatusDeriver` `KitchenOrder.cs:195-220`).

Both clients collapse Accept into Start, as the owner wants. Android: `KitchenRules.ActionsFor` :70-77 shows New→"Accept", which calls `/start` via `EndpointAction` :79. Desktop: `KitchenDisplayViewModel.cs:546-547` does the same. The legacy `/accept` endpoint and the `Accepted` state are still reachable (see KIT-009).

### a.2 Creation, routing, numbering

- Tickets are created inside the same transaction as the order change: `CreateOrder.cs:283-288` (submit=true), `SubmitOrder.cs:115-122` (batch 1), and `AppendOrderItems.cs` (batch n; idempotency key check `WasAppendedWith`, then `TicketFactory.CreateAsync`).
- `TicketFactory` (`KitchenSync.cs:166-198`) takes only the items of *this* batch with `Status==Sent` (:168), so earlier items are never resent. It makes one ticket per (PreparationStationId, SeatCode) group (:170).
- **Numbers.** Order no = `Order.OrderNumber`. Batch no = `OrderItem.BatchNumber`/`KitchenOrder.BatchNumber`. KOT no = `TicketNumber` = `"{OrderNumber}-{Batch}"`, plus `-{StationCode}` when the batch spans more than one station, plus `-{seat letters|T}` when there is more than one seat group (:177-193). There is no separate sequential KOT counter. A KOT is unique per batch × station × seat group.
- `KitchenOrderItem` (`KitchenOrder.cs:167-190`) snapshots only `Quantity`. Name, portion (`DisplayName` composes portion, `OrderItem.cs:85`), notes, modifiers, parcel and seat are read live from `OrderItem`. Sent `OrderItem`s have no mutators except cancel and `SetChair` (`OrderItem.cs:64,113`), so in practice the lines are stable. The header data (table, chairs, waiter, merged tables) is recomputed live on every DTO and print (`PrintDocuments.cs:87-172`).

### a.3 Realtime events (SignalR `RestaurantHub`, `SignalRRealtimeNotifier`)

Groups (`Hubs/HubGroups.cs`): `role:{r}`, `user:{id}`, `station:{id}`, `device:{guid}`. Role groups are joined on connect (`RestaurantHub.cs:77-82`). `JoinStation`/`LeaveStation` (:136-154) need Admin or kitchen.view/operate (:120-133). A Kitchen-role connection that binds to a station leaves `role:kitchen`.

| Event | Raised in | Audience |
|---|---|---|
| `KitchenTicketCreated` | `KitchenSync.PublishAsync` :64-78 | station + `role:kitchen` (**not Manager/Admin**) |
| `KitchenTicketUpdated` | :80-99 (every state change, cancel, settle) | station + Kitchen + Manager + the order's waiter (**not Admin**) |
| `OrderReady` (`ReadyTicketNumbers`) | :102-105, after a ticket newly becomes Ready | all Waiter/Cashier/Manager + the waiter |
| `OrderAccepted/Preparing/Served`, `OrderUpdated` | :107-133 | floor audience |
| `DocumentPrinted` / `PrintFailed` | `PrintLog.cs:117-152` | Admin+Manager (+ the reporting device or user for failures) |

Events are published after commit (`IAfterCommit`), and a publish failure is only logged. Clients resync on reconnect: Android `KitchenPage.razor:182`; desktop `ReconnectCoordinator.cs:43-49` plus a 60 s full reload (`KitchenDisplayViewModel.cs:951-966`). The Android KDS has no periodic reload, only a 30 s re-colour (:198).

### a.4 KDS screens

- **Android/shared** `Client.Shared/Pages/Kitchen/KitchenPage.razor`: columns New(+Accepted) / Preparing / Ready (:56), a PICKED strip (last 24 `Completed`, :82-108, subtitle "Confirmed by waiter"), KPIs, a delayed filter, and a station picker persisted per device. Read-only when the user lacks kitchen.operate (:142). `TicketCard.razor` shows table, channel chip, station, +ADD, elapsed, order#, waiter, qty×name (portion inside the name), a Parcel/Dine-in chip, seat, modifiers and notes. Buttons: Accept / Mark ready / Recall (:68-77). `TicketDetailPane` shows the ticket number, timeline and Print KOT.
- **Desktop** `Modules/Kitchen/KitchenDisplayView.xaml` + VM: the same 3 columns plus Picked (12). The card binds `Ticket.TicketNumber`, TableCode, StationCode, WaiterName, SeatText, IsAddBatch, IsTakeaway/IsDelivery, lines (Name, Modifiers, Notes, IsCancelled) and ElapsedText. Admin is read-only via `CanMutateTickets` :343-347. The sold-out/stock panel is on the same screen.
- **Waiter pickup**: Android `Pages/Waiter/TableDetailsPage.razor:176-193` has a per-ticket "Confirm pickup" button (→ `/pickup`) and a "Serve" button for the whole order (:591, :912). Desktop `Modules/Tables/TableDetailsViewModel.cs:29-31,231,594` has `CanConfirmPickup` and `ServeAsync`.

### a.5 Print pipeline

- **Server**: `PrintController.cs`. GET document = preview (no copy). `POST {kot|invoice|receipt}/{id}/copies` (`[Idempotent]`) → `PrintLog.ReserveAsync` (`PrintLog.cs:56-87`) takes the next copy number under a pg advisory lock (`Infrastructure/Persistence/PrintCopyAllocator.cs:19-36`). Copy 1 is the original and copy ≥2 is labelled `DUPLICATE` (`Contracts/Print/TemplateContracts.cs:193`). `PUT copies/{logId}` lets the terminal report Printed/Failed (`CompletePrint.cs`, owner/device/manager only). `POST reprints` is an audit-only reason record (Desk roles; not used for KOT, `DocumentPrinter.cs:115`). PDFs: `GET {type}/{id}.pdf`.
- **Desktop**: `Services/Printing/DocumentPrinter.cs` (reserve copy → `PrintJob`) → `PrintQueue` (one background worker per terminal, 4 attempts with 1/3/5 s delays, failed list kept in memory for 8 h, Retry reserves a NEW copy) → `PrintService` → `EscPosRenderer` → `NetworkPrinterChannel` (raw TCP, 5 s total timeout) / `RawPrinterChannel` (winspool RAW) / `WindowsPrinterChannel` (XPS). The printer profile is per terminal per `PrintDocumentType` (`PrintJob.cs:74-103`). KOT auto-print: `KotAutoPrinter` (`DocumentPrinter.cs:246-289`) reacts to `KitchenTicketCreated` on DeviceType=Kitchen terminals with AutoPrintKot set, filtered by `StationId`. Receipt auto-print happens after payment (`BillDetailViewModel.cs:1049`). Manual print/reprint/preview and a test page (`TestPrintAsync` :159) exist.
- **Android**: `Client.Shared/Services/KotPrinter.cs` reserves a copy, fetches the 80 mm PDF and hands it to the OS print dialog / browser tab, then reports. There is no ESC/POS path, no thermal path and no receipt printing on Android.
- **Cash drawer**: no ESC `p` / drawer-kick anywhere in the source (searched Desktop, Client.Shared, Android, Contracts).

---

## (b) Requirement coverage

| # | Requirement | Status | Evidence |
|---|---|---|---|
| 1.1 | Flow New→Accept(=Preparing)→Ready→Waiter pickup→Picked | **Partial** | Clients map Accept→/start (`KitchenRules.cs:79`, Desktop VM :546). No Picked status; Completed is overloaded (KIT-004). Legacy Accepted/Start still exposed (KIT-009) |
| 1.2 | Auto-route to the right station on Place Order | Implemented | `TicketFactory` `KitchenSync.cs:166-198` |
| 1.3 | Ready notifies waiter immediately | Implemented | `OrderReady` + `KitchenTicketUpdated`→waiter `KitchenSync.cs:93-105`; `NotificationRouter.cs:45` |
| 1.4 | Waiter confirms only that ready ticket (or authorised group) | **Partial/Wrong** | Per-ticket `/pickup` is OK. `/serve` completes all Ready tickets and is open to Cashier and Admin (KIT-003) |
| 1.5 | Takeaway/counter = explicit audited handover | **Missing / Wrong** | No handover command. Settle silently completes tickets (KIT-002) |
| 2.1 | Columns New / Preparing / Ready / Picked history | Implemented | `KitchenPage.razor:56,82`; desktop Picked list |
| 2.2 | Card fields | **Partial** | Missing: chairs, bill identity, prep duration (Ready shows wait time only), parcel flag on desktop, batch no (only "+ADD"), KOT no on the Android card (detail only) (KIT-008) |
| 2.3 | Tablet: big numbers, big Accept/Ready, high contrast | Partial (UNVERIFIED visually) | `btn lg` buttons `TicketCard.razor:75`; no contrast audit |
| 3.a | Simultaneous orders | Implemented | per-batch tickets, RowVersion; tests in `tests/HotelPOS.Api.Tests/KitchenApiTests.cs` |
| 3.b | Additional batch / same item in different batches | Implemented | `AppendOrderItems` + factory filter by batch |
| 3.c | Multiple stations, partial / out-of-order readiness | Implemented | per-station tickets; `OrderStatusDeriver` |
| 3.d | Waiter collects only the ready batch | Partial | `/pickup` per ticket OK; `/serve` takes everything Ready |
| 3.e | Accidental Ready + authorised recall | **Partial** | Recall exists; one tap, no reason/approval, waiter not always told (KIT-005) |
| 3.f | Item cancelled before / during preparation | Implemented (with approval) | `CancelOrderItem.cs:94-122` |
| 3.g | Prepared food cancelled / wasted | **Missing** | Ready/Completed items can't be cancelled (:120); Preparing cancel restores stock (:125) (KIT-006) |
| 3.h | Kitchen out of stock | Partial | Sold-out toggle and stock panel exist; the kitchen can't reject or flag an item on an open ticket |
| 3.i | Station device disconnect/restart | Partial | KDS resyncs; KOT auto-print loses tickets (PRN-001); Android KDS has no poll |
| 3.j | Uncollected ready food | **Partial** | "Ready · waiting N min" shown; no escalation (`KitchenPage.razor:257` excludes Ready) |
| 3.k | Takeaway direct collection | **Missing** | KIT-002/KIT-004 |
| 3.l | Table merge with food in progress | **Wrong** | KIT-001 |
| 4.1 | Kitchen: Accept & Ready only, server-side | Implemented | kitchen.operate policies; Kitchen has no orders.create |
| 4.2 | Pickup by authorised waiter/manager | **Partial** | `/complete` OK; `/serve` bypass (KIT-003) |
| 4.3 | Admin kitchen monitoring read-only | **Wrong** | Admin can complete tickets via `/serve` (KIT-003); Admin gets no live ticket events (KIT-007) |
| 4.4 | Kitchen can't touch bills/payments | Implemented | Kitchen lacks billing.*; receipt endpoints Desk-only `PrintController.cs:16-19` |
| 4.5 | SignalR group membership | Implemented | `EnsureKitchenBoardAccess` `RestaurantHub.cs:120-133` |
| 5.1 | KOT per initial/additional submission, per station; never resend | Implemented | `KitchenSync.cs:168` |
| 5.2 | Amendments: cancellation KOT / qty reduction / modifier/note correction | **Missing** | Only whole-line cancel; nothing printed (KIT-006, PRN-005) |
| 5.3 | Reprint clearly marked; no duplicate preparation | **Partial/Wrong** | "DUPLICATE" label, but a failed original makes the first real print a DUPLICATE (PRN-002); KOT reprint has no reason |
| 5.4 | Original immutable | Partial | Lines effectively stable; header rebuilt live (KIT-010) |
| 6.1 | Thermal kitchen + cashier, network, local | Implemented (desktop) | `PrinterChannels.cs` |
| 6.2 | Cash drawer | **Missing** | PRN-006 |
| 6.3 | PDF preview, receipt + KOT reprint, test print | Implemented | `DocumentPrinter.cs:128-166`; `PrintController` .pdf |
| 6.4 | Connectivity status | **Missing** | No printer status query (DLE EOT) or heartbeat; failure known only after a job fails (PRN-004) |
| 6.5 | Offline / no paper / timeout / reconnect | **Partial** | Timeout and offline → failed list. No-paper is not detected. No auto-reconnect sweep |
| 6.6 | Multiple station printers | **Partial** | One KOT printer per terminal; per-station only by one kitchen PC per station (PRN-008) |
| 6.7 | Duplicate print request | Partial | Server idempotent per key; the client mints a new key per click (PRN-008) |
| 6.8 | Print failure never blocks unrelated ops | **Partial** | Order/payment are independent of printing. One serial queue: a dead KOT printer delays receipts (PRN-003) |
| 6.9 | Reliable job status + recovery | **Partial** | Server log Reserved/Printed/Failed. The client failed list is in memory only (PRN-007) |
| 6.10 | "Payment Successful — Receipt Not Printed" + reprint without recharge | **Partial** | Reprint uses the existing payment id (`BillDetailViewModel.cs:893-897`, no new invoice). Failure is only a transient toast (PRN-007) |

---

## (c) Issues

### KIT-001 — Merging orders cancels in-flight kitchen tickets while the items stay billable — **P0**
- **Evidence**: `Features/Orders/Commands/MergeOrders.cs:93-97` moves every non-cancelled source item (`Order.ActiveItems`, `Order.cs:172`) to the target, still in status `Sent`. :110-117 then calls `ticket.Cancel()` on every open source ticket, which marks every `KitchenOrderItem.IsCancelled` (`KitchenOrder.cs:126-139`; allowed from Preparing and Ready too). No tickets are created for the target, and no `KitchenSync.PublishAsync` runs (only order/table events :164-176). Follow-on crash: `CancelOrderItem.cs:90` `tickets.First(t => t.Items.Any(i => i.OrderItemId == itemId))` loads tickets by the target order id, so a moved item has no ticket there and `First` throws InvalidOperationException → 500.
- **Repro**: T1 order A (Biryani, ticket Preparing); T2 order B. `POST api/orders/merge {Source:A, Target:B}`. Refresh the KDS: the Biryani ticket shows as Cancelled (or disappears from the open board). Order B's bill still charges for the Biryani. Then `POST api/orders/B/items/{biryaniItemId}/cancel` → 500.
- **Root cause**: the merge treats source tickets as garbage instead of re-parenting them.
- **Fix**: do not cancel. Re-parent instead: add `KitchenOrder.ReassignOrder(Order target)` (sets OrderId/Order; status, items and TicketNumber unchanged; audit `KitchenTicketReassigned`). In the merge, call it for every source ticket, then `KitchenSync.Recompute(target, allTargetTickets, target.Table)` and publish `KitchenTicketUpdated` for each moved ticket. Alternative: forbid the merge while source tickets are New/Preparing/Ready. Also make `CancelOrderItem` look up the ticket by `KitchenOrderItems.OrderItemId` instead of by order, and return NotFound when there is none.
- **Verification**: `MergeOrders_KeepsOpenTicketsLive_AndBillMatchesKitchen` and `CancelOrderItem_AfterMerge_FindsTicket_NoServerError` in `tests/HotelPOS.Application.Tests/Orders/OrderTests.cs`. API: `Merge_WithPreparingTicket_KdsStillShowsIt` in `tests/HotelPOS.Api.Tests/KitchenApiTests.cs`. No test references `MergeOrders` today.

### KIT-002 — Settling a bill force-completes unprepared tickets (takeaway, delivery, bill-before-ready) — **P1**
- **Evidence**: `Domain/Orders/Order.cs:292-295` lets non-DineIn orders (or any order when `AllowBillBeforeReady`, `RequestBill.cs:106`) request a bill while still in the kitchen band. `BillWorkflow.cs:205-209` → `KitchenOrder.CloseOnSettle` (`KitchenOrder.cs:114-124`) sets **any** open status (New/Preparing) to Completed with `CompletedBy = cashier`, bypassing the state machine. `ListKitchenTicketsQuery` shows only open statuses (`ListKitchenTickets.cs:20-23,39`), so the ticket vanishes from the KDS and appears under PICKED "Confirmed by waiter" (`KitchenPage.razor:87`).
- **Repro**: create a takeaway order and submit it (ticket New). Request the bill, finalize and pay cash. The KDS no longer shows the ticket, and the Completed page lists it as picked.
- **Root cause**: "paid ⇒ handed over" is assumed. The cases where people pay first are not considered.
- **Fix**: `CloseOnSettle` must only close `Ready` tickets, and must record `CompletionKind = SettledHandover`. New/Accepted/Preparing stay open. The order is closed but `KitchenOrder` remains on the board. `ListKitchenTickets` must not filter by order status (it doesn't today). The derived order status must not reopen a Completed order, which `ApplyKitchenStatus` already guards (`Order.cs:282`). Add a `KitchenTicketDto.IsPaid` flag so the board can show "PAID – counter".
- **Verification**: `SettleTakeaway_BeforeReady_LeavesTicketsOpenOnKds` and `SettleAfterReady_RecordsSettledHandover_NotWaiterPickup` in `tests/HotelPOS.Application.Tests/Billing/BillingTests.cs`.

### KIT-003 — `POST api/orders/{id}/serve` bypasses the pickup authorisation (Admin and Cashier can confirm pickup; all ready tickets at once) — **P1**
- **Evidence**: `ServeOrder.cs:16-19` requires only `orders.create`. Admin gets every permission except kitchen.operate (`RolePermissionMap.cs:8`) and `PermissionAuthorization.cs` lets Admin pass non-kitchen policies. Cashier has orders.create (:35). The handler completes **every** Ready ticket (:48-58) with no role or ownership check. Compare `CompleteKitchenTicket.cs:27-31` (Waiter/Manager only) and `tests/HotelPOS.Api.Tests/KitchenMonitoringAndPickupApiTests.cs:47-50`, which only checks `/complete` and `/pickup` for Admin.
- **Repro**: as admin, `POST api/orders/{id}/serve` on an order with a Ready ticket → 200; the ticket is Completed and audited `OrderServed` by admin.
- **Fix**: give `ServeOrderCommand` the same rule as Complete: Waiter (owner of the order or assigned to it) or Manager. Reject Admin/Cashier with 403. Add an optional `TicketIds` body (`ServeOrderRequest { IReadOnlyList<int>? TicketIds }`) so a waiter can pick up an authorised subset; null keeps today's behaviour. Put the rule in a shared `PickupPolicy.CanConfirm(ICurrentUser, Order)` used by both handlers.
- **Verification**: `Serve_AsAdmin_IsForbidden`, `Serve_AsCashier_IsForbidden`, `Serve_WithTicketIds_CompletesOnlyThose` in `tests/HotelPOS.Api.Tests/KitchenMonitoringAndPickupApiTests.cs`.

### KIT-004 — No real "Picked"/handover model; Completed conflates waiter pickup, bulk serve and cashier settle; no takeaway handover — **P1**
- **Evidence**: enum `KitchenOrderStatus.cs` has no Picked status. `Completed` is written by `Complete` (waiter), `ServeOrder`, and `CloseOnSettle` (cashier). `CompletedBy` is the only discriminator. There is no command for counter/takeaway handover, so takeaway tickets need a Waiter/Manager to "pick up" (Cashier is refused by `CompleteKitchenTicket.cs:27`).
- **Repro**: on a takeaway order, a cashier at the counter can't mark the ready parcel handed over except by settling (KIT-002) or calling a manager.
- **Fix**: see design (d): add `PickupKind` (WaiterPickup, CounterHandover, SettledHandover, ManagerOverride) and `HandoverCommand(int TicketId, string? CollectedBy)`. Allowed when `Order.OrderType != DineIn` and the user has the new permission `kitchen.handover` (Cashier/Manager by default) and the setting `Kitchen.AllowCounterHandover` is on. Audit `KitchenTicketHandedOver`.
- **Verification**: `Handover_Takeaway_ByCashier_RecordsCounterHandover` and `Handover_DineIn_IsRejected` in `tests/HotelPOS.Application.Tests/Kitchen/KitchenTests.cs`.

### KIT-005 — Recall is a single unconfirmed tap with no reason or authorisation, and the waiter may not be told — **P2**
- **Evidence**: `KitchenRules.cs:75` makes Recall the only (primary) button on a Ready card (`TicketCard.razor:72-76`); desktop `RecallCommand` `KitchenDisplayViewModel.cs:559`. `RecallKitchenTicketCommand(int Id)` has no reason (`RecallKitchenTicket.cs:9`). The waiter only gets `KitchenTicketUpdated`, which refreshes pages without a notification. The `OrderPreparing` notification fires only when the derived order status changes (`KitchenSync.cs:107-119`), not when other tickets are still Preparing.
- **Fix**: `RecallKitchenTicketCommand(int Id, RecallRequest Input)` with `Reason` required (and an optional manager approval, setting `Kitchen.RecallNeedsApproval`). The client confirms in a dialog, and the Recall button is styled secondary. Publish a new `HubEvents.KitchenTicketRecalled` to the waiter so `NotificationRouter` alerts them.
- **Verification**: `Recall_WithoutReason_IsValidationError` and `Recall_NotifiesWaiter` in `tests/HotelPOS.Application.Tests/Kitchen/KitchenTests.cs`. `TicketCard_Recall_AsksForConfirmation` in `tests/HotelPOS.Client.Tests/KitchenBoardTests.cs`.

### KIT-006 — Amendments limited to whole-line cancel; prepared/wasted food not modelled; stock restored for food already cooked — **P2**
- **Evidence**: the only amendment is `CancelOrderItem` (whole line). No quantity reduction or modifier/note correction exists for Sent items (`OrderItem.cs` has no mutator). Ready/Completed items: "already Ready and cannot be cancelled" (`CancelOrderItem.cs:120-121`), so a prepared-then-refused dish has no path at all. A Preparing cancel calls `_stock.RestoreAsync` (:125), so stock is returned for food that was (partly) made and waste is not recorded. The kitchen can't mark a line unavailable on an open ticket.
- **Fix**: add `OrderItemAmendment` (Id, OrderItemId, KitchenOrderId, Kind {Cancel, QtyReduce, NoteFix, ModifierFix, Wasted}, OldQty, NewQty, Reason, ApprovedBy, At). Add `KitchenOrderItem.ReduceQuantity(int newQty)`. For a cancel at ≥Preparing, take `WasteDisposition {RestoreStock, RecordWaste}` and default to RecordWaste (call the existing stock waste path, `WasteStockCommand` used by the KDS stock panel). Allow cancelling Ready items with manager approval and RecordWaste. Each amendment emits `KitchenTicketUpdated` and a cancellation/amendment KOT (PRN-005).
- **Verification**: `CancelPreparing_DefaultsToWaste_NotStockRestore` and `CancelReady_WithApproval_RecordsWaste` in `tests/HotelPOS.Application.Tests/Orders/OrderTests.cs`.

### KIT-007 — Monitoring boards are not live: Manager/Admin miss `KitchenTicketCreated`, Admin misses `Updated`, Android has no poll — **P2**
- **Evidence**: audience `KitchenSync.cs:77` (station + Kitchen) and :93-98 (no Admin). An Admin or Manager on "All stations" joins no station group (`WebRealtimeClient.JoinStationAsync`, desktop `RealtimeClient.cs:263-288`). The Android `KitchenPage.razor` refreshes only on events or reconnect (:179-182); its 30 s timer only re-colours (:198). Desktop reloads every 60 s, which masks the problem there.
- **Fix**: add `Roles.Manager, Roles.Admin` to both kitchen audiences (or a `role:kitchen-monitor` group joined by anyone with kitchen.view). Add a 60 s `RefreshAsync` to the Android KDS timer.
- **Verification**: `TicketCreated_ReachesManagerAndAdmin` in `tests/HotelPOS.Api.Tests/KitchenMonitoringAndPickupApiTests.cs` (hub test client). `KitchenPage_PollsEveryMinute` in `tests/HotelPOS.Client.Tests/KitchenBoardTests.cs`.

### KIT-008 — KDS card is missing required fields; uncollected ready food is never escalated — **P2**
- **Evidence**: `KitchenTicketDto` carries `ChairNumbers`/`KotHeader` (`KitchenTickets.cs:174-175`) but neither client renders them (no binding in `KitchenDisplayView.xaml`; not in `TicketCard.razor`). There is no bill identity (BillLetter/split) in the DTO. The desktop card has no per-line parcel flag (no `IsParcel` binding). Batch number appears only as "+ADD". There is no prep duration (Started→Ready). Lateness counts from `CreatedAtUtc` in every column (`TicketCard.razor:95`). `AnnounceNewlyLate` skips Ready (`KitchenPage.razor:257`), so nobody is alerted about food waiting for pickup.
- **Fix**: add `BillLetter`, `PrepSeconds` (Ready−Started) and `ReadyWaitWarnMinutes` handling. Render chairs, batch "B2", KOT no and parcel on both cards. Raise `TicketUncollected` (client-side for the KDS; server-side `OrderReady` re-ping to the waiter after N min, setting `Kitchen.PickupWarnMinutes`).
- **Verification**: `TicketCard_ShowsChairsBatchKotAndParcel` in `tests/HotelPOS.Client.Tests/KitchenBoardTests.cs`. `Card_ShowsPrepDuration` in `tests/HotelPOS.Desktop.Tests/Kitchen/KitchenDisplayViewModelTests.cs`.

### KIT-009 — Legacy intermediate state and buttons remain; pickup button shown to roles the server rejects — **P3**
- **Evidence**: `/accept` (`KitchenController.cs:37-40`) still produces `Accepted`, after which both clients show a separate "Start" button (`KitchenRules.cs:73`, desktop `ShowStart` :141). The Android `Confirm pickup` and `Serve` buttons are gated by `orders.create` (`TableDetailsPage.razor:186,571,591`), so a Cashier sees them; the server answers 403 for pickup.
- **Fix**: make `AcceptKitchenTicketCommand` call `Start` (New→Preparing) and keep `/start` as an alias. Map legacy `Accepted` rows to the Preparing column. Gate the pickup UI on the role (Waiter/Manager) or on a `kitchen.pickup` permission.
- **Verification**: `Accept_GoesStraightToPreparing` in `tests/HotelPOS.Application.Tests/Kitchen/KitchenTests.cs`. `ConfirmPickup_HiddenForCashier` in `tests/HotelPOS.Client.Tests/WaiterScreensTests.cs`.

### KIT-010 — KOT header is not immutable (rebuilt from live table, chairs and waiter) — **P3**
- **Evidence**: `PrintDocuments.cs:98-143` and `KitchenTickets.cs:155-175` read the current `Order.Table`, active `OrderChairs` and waiter. After a table transfer, chair change or waiter reassignment, a reprint or KDS view shows a different header from the original slip.
- **Fix**: snapshot `TableLabel`, `ChairsLabel` and `WaiterName` on `KitchenOrder` at creation (nullable columns; fall back to live data for old rows). Show "now at T7" separately when the table differs.
- **Verification**: `KotReprint_AfterTransfer_KeepsOriginalHeader_ShowsNowAt` in `tests/HotelPOS.Application.Tests/Print/PrintTests.cs`.

### PRN-001 — KOT auto-print relies on a live SignalR event; tickets created while the kitchen PC is offline or restarting are never printed — **P1**
- **Evidence**: the only automatic KOT trigger is `KotAutoPrinter.OnTicketCreated` (`DocumentPrinter.cs:262,279-289`). There is no catch-up on reconnect: `ReconnectCoordinator` only refreshes pages, and nothing queries "tickets without an original printed copy". With two kitchen terminals both `StationId=null` and AutoPrintKot on, both print (the second copy says DUPLICATE).
- **Repro**: unplug the kitchen PC network, place an order, reconnect. The KDS shows the ticket; no KOT is printed.
- **Fix**: server query `GET api/print/kot/pending?stationId=&since=` → tickets of the station with no `PrintLogs` row `Result=Printed` (Kot, DocumentId). `KotAutoPrinter` calls it on start, on `Reconnected` and every 60 s, and prints those. To stop double printing, add a server-side claim: `POST kot/{id}/copies` with `AutoPrint=true` returns 409 when an auto copy is already Reserved/Printed for that ticket.
- **Verification**: `KotAutoPrinter_OnReconnect_PrintsMissedTickets` in `tests/HotelPOS.Desktop.Tests/Printing/PrintQueueTests.cs`. `PendingKot_ExcludesPrintedOriginals` and `AutoCopy_SecondTerminal_Gets409` in `tests/HotelPOS.Api.Tests/PrintApiTests.cs`.

### PRN-002 — A failed original consumes copy 1, so the first copy that actually prints says "DUPLICATE" — **P1**
- **Evidence**: `PrintLogEntry.cs:6-8` ("A failed copy keeps its number; printing again takes the next one"), `PrintQueue.Retry` :150-158 (`Renew` reserves the next copy), `PrintCopies.LabelFor` (`TemplateContracts.cs:193`). A KOT whose first send failed reaches the kitchen only as a DUPLICATE. Kitchens commonly discard duplicates to avoid double preparation, so the food is not made; the customer's only receipt is also stamped duplicate. Nothing distinguishes a "REPRINT (reason)" from an automatic retry. KOT reprints record no reason (`DocumentPrinter.cs:115`).
- **Fix**: label by *successful* copies. On reserve, compute `IsOriginal = !exists(Result==Printed)` and stamp `CopyLabel = null | "REPRINT n"`. Mark a retry of a failed original as the original (`RetryOfLogId` column). Require a reason for KOT reprints (`ReprintRequest` for Kot) and print "REPRINT – NOT A NEW ORDER" on a KOT.
- **Verification**: `Reserve_AfterFailedOriginal_IsStillOriginal` and `Reprint_AfterPrintedOriginal_LabelledReprint` in `tests/HotelPOS.Application.Tests/Print/PrintLogTests.cs`.

### PRN-003 — One serial print queue per terminal: a dead printer delays every other document — **P2**
- **Evidence**: one worker, "one job at a time, in order" (`PrintQueue.cs:94,207-219`). Each failing job costs up to 4×5 s (`NetworkPrinterChannel` timeout :25) + 9 s of delays (:68) ≈ 29 s before the next job starts. Several queued KOTs to an offline kitchen printer delay a cashier receipt by minutes.
- **Fix**: one channel/worker per `PrinterProfile.Target` (a `ConcurrentDictionary<string, Channel<PrintJob>>`). Add a circuit breaker per target: after N consecutive failures, fail fast for 30 s and mark the printer Offline.
- **Verification**: `DeadKitchenPrinter_DoesNotDelayReceiptPrinter` in `tests/HotelPOS.Desktop.Tests/Printing/PrintQueueTests.cs`.

### PRN-004 — "Printed" means "bytes accepted"; partial sends are retried in full; no printer status — **P2**
- **Evidence**: `NetworkPrinterChannel.SendAsync` (:27-43) shares one 5 s timeout across connect, write and flush. A timeout after a partial write throws, and `PrintQueue.ProcessAsync` (:224-253) resends the whole document under the same copy number, so the kitchen can get a duplicate physical KOT with no DUPLICATE label. `RawPrinterChannel` succeeds once the spooler accepts. Neither queries ESC/POS status (`DLE EOT`), so paper-out or cover-open is reported Printed. There is no printer connectivity indicator.
- **Fix**: separate the connect timeout (retryable) from the write phase. Only retry when the failure happened before the first byte was written; afterwards, mark the job `Uncertain` and ask the user. Add `IPrinterStatusProbe.ProbeAsync(PrinterProfile) → {Online, PaperOut, CoverOpen, Offline}` using `DLE EOT 1/2/4` on network and raw printers. Show it on the Printers screen and in a shell badge, and probe before and after the job.
- **Verification**: `NetworkChannel_TimeoutAfterWrite_IsNotResent` and `StatusProbe_PaperOut_FailsJob` in `tests/HotelPOS.Desktop.Tests/Printing/PrintQueueTests.cs` (fake TCP listener).

### PRN-005 — Cancellations and amendments never print at the station — **P2**
- **Evidence**: `KotAutoPrinter` subscribes only to `KitchenTicketCreated` (:262). `CancelOrderItem` and `CancelOrder` publish `KitchenTicketUpdated` only. A cancelled line appears on paper only if someone reprints, and then as "(CANCELLED)" on a DUPLICATE (`EscPosRenderer.cs:196,233`). A printer-only station keeps cooking cancelled food.
- **Fix**: add `PrintDocumentType.KotAmendment` (enum value 4, append-only), built from `OrderItemAmendment` rows (KIT-006). `KotAutoPrinter` also handles a new `KitchenTicketAmended` event. Print a heading "CANCEL / QTY CHANGE – {TicketNumber}".
- **Verification**: `CancelItem_AutoPrintsCancellationKot` in `tests/HotelPOS.Desktop.Tests/Printing/PrintQueueTests.cs`.

### PRN-006 — No cash drawer support — **P2**
- **Evidence**: no drawer-kick command (`ESC p m t1 t2`) in `EscPosRenderer.cs` or anywhere else in src. `ICashDrawer` (`Modules/Cash/ShiftBarViewModel.cs:22`) only handles shifts.
- **Fix**: add `PrinterProfile.OpenDrawer` (bool) and `DrawerPin` (0/1). `EscPosRenderer` appends `1B 70 pin 19 FA` to the receipt for cash payments. Add `IDocumentPrinter.OpenDrawerAsync(string reason)`, a manual "No sale" action audited `CashDrawerOpened` with an approval rule.
- **Verification**: `Receipt_CashPayment_EndsWithDrawerKick` in `tests/HotelPOS.Desktop.Tests/Printing/EscPosRendererTests.cs`.

### PRN-007 — Print failure state is volatile: failed jobs live in memory, there is no persistent "Receipt not printed" state, and Android reports "Printed" when the PDF opens — **P2**
- **Evidence**: `_failed` is an in-memory list pruned after 8 h (`PrintQueue.cs:102,291-303`), so an app restart loses it. After payment the only signal is a toast with Retry (:263). The bill screen has no "Payment successful — receipt not printed" state. Android `KotPrinter.cs:39-43` reports success when the OS opens the PDF, not when it prints. `PrintReceiptAsync` reprints only the last payment's receipt (`BillDetailViewModel.cs:893-897`).
- **Fix**: derive failed and unconfirmed jobs from the server `PrintLogs` (`Result in (Failed, Reserved older than 2 min)`) via `GET api/print/failures?deviceId=`, and show them in `PrintLogView` and a shell badge. Add `BillDetailDto.ReceiptPrintState {Printed, Failed, None}` from the print log and show a banner "Payment successful — receipt not printed [Reprint]". Rename the Android result to `Output=Pdf` (already `PrintResult.Printed` for PDFs) instead of a printer copy. Add a payment picker for receipt reprint.
- **Verification**: `BillDetail_ShowsReceiptNotPrintedBanner_AfterFailedCopy` in `tests/HotelPOS.Desktop.Tests/...BillDetail*`. `Failures_Endpoint_ListsUnconfirmedCopies` in `tests/HotelPOS.Api.Tests/PrintApiTests.cs`.

### PRN-008 — Printer routing and duplicate-request gaps — **P3**
- **Evidence**: printer profiles are keyed only by `PrintDocumentType` per terminal (`PrintJob.cs:83-84`), so one PC can't drive a separate printer per station. `DocumentPrinter.ReserveAsync` mints `Guid.NewGuid()` per call (:202), so two quick Print clicks give two physical copies (original + DUPLICATE). The server idempotency only covers transport retries.
- **Fix**: `ClientSettings.KotPrinters: Dictionary<int stationId, PrinterProfile>`, falling back to the Kot profile. Use a per-document client debounce key (`{type}:{id}:{minute}`) passed as the Idempotency-Key for user-initiated prints.
- **Verification**: `KotAutoPrinter_RoutesByStationProfile` and `DoubleClickPrint_ReservesOneCopy` in `tests/HotelPOS.Desktop.Tests/Printing/PrintQueueTests.cs`.

**UNCONFIRMED (not verified)**: (1) whether `GET api/orders/{id}` (used by the Kitchen KDS, `Client.Shared/Services/KitchenApi.cs:26-27`) exposes bill or price data to the Kitchen role; (2) tablet contrast and size against the owner's mock-ups (no visual run); (3) whether `[Idempotent]` middleware replays the cached `copies` response for every retry path (only the attribute was seen).

---

## (d) Proposed design (minimal, backward compatible)

1. **Status model (no enum renumbering).** Keep `KitchenOrderStatus` values. Treat `Completed` as "Picked" and add a discriminator instead of a new status:
   ```csharp
   public enum PickupKind { WaiterPickup = 1, CounterHandover = 2, SettledHandover = 3, ManagerOverride = 4 }
   // KitchenOrder
   public PickupKind? PickupKind { get; private set; }
   public void Complete(int userId, DateTime nowUtc, PickupKind kind = PickupKind.WaiterPickup);
   public void HandOver(int userId, DateTime nowUtc, string? collectedBy);   // Ready → Completed, CounterHandover
   public void CloseOnSettle(int userId, DateTime nowUtc);                   // only Ready → Completed(SettledHandover); others untouched
   public void ReassignOrder(Order target);                                  // KIT-001
   ```
   Migration: nullable int column `KitchenOrders.PickupKind`. Backfill `WaiterPickup` where `CompletedBy` is a Waiter or Manager user, else `SettledHandover`. Optionally deprecate `Accepted` (no data migration needed; map it to the Preparing column). If a real `Picked=7` value is ever wanted, append it; never renumber, because ints are persisted.
2. **Commands and endpoints.**
   - `HandoverKitchenTicketCommand(int Id, HandoverRequest { string? CollectedBy })` → `POST api/kitchen/orders/{id}/handover`, permission `kitchen.handover` (new; Cashier+Manager default; setting `Kitchen.AllowCounterHandover`). Only allowed when `OrderType != DineIn`.
   - `ServeOrderCommand(int Id, ServeOrderRequest? Input)` with `IReadOnlyList<int>? TicketIds`, sharing the `PickupPolicy` rule with `CompleteKitchenTicketCommand` (Waiter/Manager; never Admin or Cashier).
   - `RecallKitchenTicketCommand(int Id, RecallRequest { string Reason; ManagerApproval? Approval })`.
   - `AmendOrderItemCommand(int OrderId, int ItemId, AmendItemRequest { AmendKind Kind; int? NewQuantity; string? Note; string Reason; WasteDisposition Disposition; ManagerApproval? Approval })` + table `OrderItemAmendments`.
3. **Events.** `KitchenTicketRecalled`, `KitchenTicketAmended`, `KitchenTicketHandedOver` (audience: station, Kitchen, Manager, Admin, waiter). Add Manager and Admin to `KitchenTicketCreated`/`Updated`.
4. **Printing.** Server: `GET api/print/kot/pending`, `GET api/print/failures`, `ReserveCopyRequest.AutoPrint` (bool), and `PrintLogs.RetryOfLogId` (nullable bigint). Change the copy label rule to "first *Printed* copy is the original; later ones say REPRINT". Add `PrintDocumentType.KotAmendment = 4` (append). Client: per-target queues with a circuit breaker, `IPrinterStatusProbe`, `PrinterProfile.OpenDrawer/DrawerPin`, `ClientSettings.KotPrinters` by station.
5. **Snapshot.** `KitchenOrders.TableLabelAtCreate`, `ChairsLabelAtCreate`, `WaiterNameAtCreate` (nullable text; null falls back to live data).

All additions are nullable columns or appended enum values. Older clients keep working because `/complete`, `/pickup`, `/serve` without a body and `/start` behave as today, except for the authorisation tightening on `/serve`.

---

## (e) Existing tests and gaps

**Present (by name or file):**
- `tests/HotelPOS.Application.Tests/Kitchen/KitchenTests.cs`: state machine and idempotent transitions.
- `tests/HotelPOS.Api.Tests/KitchenApiTests.cs`: role matrix incl. `kitchen1 POST /api/orders/1/serve → 403`.
- `tests/HotelPOS.Api.Tests/KitchenMonitoringAndPickupApiTests.cs`: `ScenarioB_AdminCanMonitorKitchenDisplay_ButDirectMutationEndpointsAreRejected` (accept/start/ready/recall/complete/pickup only) and `ScenarioC_SimplifiedKitchenFlow_IdempotentTransitions_AndWaiterPickupAcrossStations`.
- `tests/HotelPOS.Api.Tests/SeatGroupProductionApiTests.cs`: `KitchenTickets_PrintTheTable_MergedTables_AndSeatGroup_OnlyTheirOwnDishes_AndAdditionsOnlyWhatIsNew`.
- `tests/HotelPOS.Application.Tests/Print/{PrintLogTests,PrintTests,PortionPrintTests,TemplateTests}.cs`; `tests/HotelPOS.Api.Tests/PrintApiTests.cs`, `DocumentsApiTests.cs`.
- `tests/HotelPOS.Desktop.Tests/Printing/{PrintQueueTests (incl. KotAutoPrinter),EscPosRendererTests,PrintLogViewModelTests}.cs`; `Kitchen/{KitchenDisplayViewModelTests,AdminMonitoringAndPickupTests}.cs`.
- `tests/HotelPOS.Client.Tests/{KitchenBoardTests,KitchenRulesTests,PrintKotButtonTests,NotificationTests}.cs`.

**Gaps (no test today):**
- Any `MergeOrders` test (zero references in tests/), especially merging with open tickets (KIT-001).
- Settling takeaway/delivery or bill-before-ready with New/Preparing tickets (KIT-002).
- `/serve` as Admin or Cashier (KIT-003); there is only a kitchen→403 row.
- Recall notifying the waiter, and recall reason (KIT-005).
- Cancel at Preparing restoring stock versus recording waste; cancelling Ready food (KIT-006).
- Manager/Admin hub audiences for `KitchenTicketCreated` (KIT-007).
- KOT auto-print after disconnect; two terminals auto-printing (PRN-001).
- Copy label after a failed original (PRN-002).
- Head-of-line blocking across printers (PRN-003); partial write or paper-out (PRN-004).
- Cancellation KOT (PRN-005), drawer kick (PRN-006), receipt-not-printed state after restart (PRN-007).
- Physical printer and hardware runs are still blocked (`06_MASTER_ISSUE_REGISTER.md` HW-1).
