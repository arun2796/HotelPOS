# 28 Database and API Changelog

Every schema, endpoint, contract or behaviour change of this effort, newest last. A phase adds its entries at its gate.
All migrations are additive; older clients keep working unless a line says otherwise.

## Phase 2B — P0 containment (commits 0004f69 … ba39ea3)

### Database
| Migration | Change | Backfill | Used by |
|---|---|---|---|
| `20261202035944_Phase37_OrderBatchKeys` | New table `OrderBatchKeys(IdempotencyKey uuid PK, OrderId int FK→Orders cascade, BatchNumber int, CreatedAtUtc timestamptz)`, index on `OrderId`. New nullable column `KitchenOrders.MergedFromOrderId int`. | `INSERT … SELECT "LastAppendKey", "Id", max batch FROM Orders WHERE LastAppendKey IS NOT NULL ON CONFLICT DO NOTHING`. Ran on empty tables in tests; **verify with data on a copy of a real DB in Phase 21.** | ORD-001 (append idempotency), KIT-001 (merge keeps tickets) |

`Orders.LastAppendKey` stays (still written, still read as a fallback). Rows in `OrderBatchKeys` are never purged.

### API
| Endpoint | Change | Roles |
|---|---|---|
| `GET api/orders/by-key/{key:guid}` | **New.** The order created, or appended to, with that Idempotency-Key; 404 `NOT_FOUND` for an unknown key; another waiter's dine-in order is refused like `GET api/orders/{id}`. | Same as `GET api/orders/{id}` (all signed-in roles); line added to `tests/HotelPOS.Api.Tests/authorization-matrix.txt`. |
| `POST api/orders`, `POST api/orders/{id}/items` (idempotent routes) | Behaviour: a 409 whose code is `CONCURRENCY_CONFLICT`, `TABLE_NOT_AVAILABLE`, `ORDER_LOCKED` or `BILL_CLAIMED` is **no longer stored** for replay; the same key can be retried after the state changes. Other 4xx are still stored. | — |
| `POST api/orders/{id}/items` | Behaviour: a key already used for a *different* order returns `409 DUPLICATE`; a key already used for this order returns the order without a new batch (any earlier append, not only the latest). | — |
| `POST api/orders/merge` | Behaviour: a Draft source or target is refused (`409 ORDER_LOCKED`); the source's open kitchen tickets move to the target (status kept, batch shifted after the target's batches) instead of being cancelled; no stock movement. | unchanged |

### Contracts (DTOs)
| Type | Change |
|---|---|
| `TableDto` | Computed read-only `ActiveGroupCount`, `HasSeveralGroups` (from `BillLetters`). Serialised like `AvailableBillLetters`; old clients ignore them. |
| `WebDraft` (Android local store, not an API type) | `PendingRequest` (string JSON), `PendingIsAppend` (bool). Old drafts load with both empty. |
| `LocalDraft` (desktop) | unchanged shape; `ILocalDraftStore` gained `TrySave` / `TryDelete`. |

### Behaviour changes (no schema)
- **Payment and kitchen tickets (BIL-001, KIT-002):** `KitchenOrder.CloseOnSettle` closes only `Ready` tickets. Settling a bill leaves the order `Paid` while any ticket is New/Accepted/Preparing; `KitchenSync.Recompute(…, closeSettledOrder)` closes the order when the last ticket leaves the kitchen (setting `AutoCloseOnFullPayment`).
- **Money counting (SHF-001, RPT-001):** shift expected cash, shift payment rows and the payments report count every payment except `Voided`; a fully refunded payment stays a sale next to its refund row.
- **Multi-group tables (FLR-001):** clients no longer open `Table.CurrentOrderId` when `HasSeveralGroups`. The server still sets `CurrentOrderId` (oldest group) for compatibility.

### Realtime events
No event added or removed. Merge now also publishes `KitchenTicketUpdated` for each moved ticket.

### Rollback notes
`Phase37_OrderBatchKeys` Down drops `OrderBatchKeys` and `KitchenOrders.MergedFromOrderId`; the application then falls back to `Orders.LastAppendKey` (single-key idempotency, the old behaviour).

## Phase 3 — State machines and transition matrix (commits 37ec154 … f7ac25b)

### Database
| Migration | Change | Backfill | Used by |
|---|---|---|---|
| `20261202073854_Phase38_KitchenPickupKind` | New nullable `KitchenOrders.PickupKind integer` with `CK_KitchenOrders_PickupKind` (NULL or 1-4). | `UPDATE "KitchenOrders" SET "PickupKind" = 1 (WaiterPickup) when the completing user has role Waiter or Manager, else 3 (SettledHandover), `WHERE "Status" = 5`. Ran on an empty table in tests; **verify with data on a copy of a real DB in Phase 21.** | KIT-004 |

Rolled back by `Down` (drops the check and the column); nothing else reads the column yet except the new `pickedByMe` filter.

### API and contracts
| Item | Change |
|---|---|
| `KitchenTicketDto.PickupKind` | **New** nullable enum (`WaiterPickup=1`, `CounterHandover=2`, `SettledHandover=3`, `ManagerOverride=4`; append only). Null until the ticket is Completed. Old clients ignore it. |
| `GET api/kitchen/orders/completed` | New optional query `pickedByMe=true`: only Completed tickets of the day that this user picked up as a waiter (`PickupKind = WaiterPickup`, `CompletedBy` = caller). Route, policy (`kitchen.view`) and roles unchanged, so the authorization matrix is unchanged. |
| `POST api/kitchen/orders/{id}/accept` | Behaviour: now moves New straight to **Preparing** (stamps AcceptedAt/By and StartedAt) and answers the ticket as it is when repeated. `POST .../start` does the same for old clients. The ticket status `Accepted` is never produced any more; a row persisted as Accepted can still be started, marked Ready or cancelled (`Accepted -> Ready` is new). |
| `POST api/kitchen/orders/{id}/complete`, `/pickup`, `POST api/orders/{id}/serve` | Behaviour: the ticket records `PickupKind = WaiterPickup`. Payment closing a Ready ticket records `SettledHandover`. |
| Kitchen report "prep time" | Now measures accept -> ready (Accept starts cooking). |

### Behaviour changes (no schema)
- **Table status (FLR-013):** a table's `Status`, `GuestCount` and `CurrentOrderId` are derived from **all** active groups (orders not Paid/Completed/Cancelled) by one writer, `TableOccupancy.Apply`: most urgent wins (Ready > Billing > Preparing > Ordering > Occupied), guests = sum of groups, `CurrentOrderId` = oldest active group (kept for clients), no group and no chair in use = Available, OutOfService and merged companions untouched. Old `Table.FollowOrder/FollowKitchen/AttachOrder/AttachChairOrder/DetachOrder/SetGuestCount` are removed.
- **Pickup button (KIT-009):** both clients show Confirm pickup only to Waiter/Manager sessions (what the server accepts); the legacy Accepted ticket shows as Preparing; the desktop Start button is gone.
- `StatusPresentation.For(KitchenOrderStatus.Accepted)` now reads "Preparing".

### Realtime events
No event added or removed. `TableStatusChanged` now carries the derived status and guest count.

### Rollback notes
`Phase38_KitchenPickupKind` Down removes the column and constraint; no code path depends on it for correctness. Reverting the table-derivation commit restores the pointer-order writers.

## Phase 4 — Tables, chairs and independent groups (Tasks 1-10)

### Database
| Migration | Change | Backfill | Used by |
|---|---|---|---|
| `20261202091059_Phase39_ChairLifecycle` | `Chairs.IsActive boolean NOT NULL DEFAULT true`; `OrderChairs.HoldExpiresAtUtc timestamptz NULL`; `OrderChairs.ReleaseReason integer NULL` with `CK_OrderChairs_ReleaseReason` (NULL or 1-7); `CK_Chairs_Status` now allows 6 (PaidSeated), `CK_Tables_Status` allows 8 (Cleaning). | FLR-003 repair: `UPDATE "Chairs" SET "Status" = 1 WHERE "Status" IN (2, 3)` and no active `OrderChairs` row. Ran on an empty database in tests; **verify on a copy of real data in Phase 21.** | T1 (schema), T2 (PaidSeated/Cleaning), T6 (hold), T8 (IsActive) |

Not in this migration (plan T1 text): `OrderChairs.ChairId` FK stays **Cascade** (moved to Task 8 together with the soft delete, see 32); `OrderItems.ChairId -> Chairs ON DELETE SET NULL` already existed.

### Settings (seeded when missing, so existing databases get them on the next start)
`Floor.ReleaseChairsOn` = `Departure` (or `Payment`), `Floor.PaidSeatedReleaseMinutes` = 15, `Floor.CleaningRequired` = false, `Floor.DraftHoldMinutes` = 20 (BD-01, BD-02). Validated by `SettingRules` (mode is Departure or Payment; minutes 1-1440). Desktop settings screen shows them under "Floor".

### Contracts
`ChairStatus.PaidSeated = 6`, `TableStatus.Cleaning = 8`, new enum `ChairReleaseReason` (Paid=1, Departed=2, Moved=3, Left=4, Cancelled=5, Consolidated=6, Expired=7), all append only. Labels: "Paid, still seated"; `StatusPresentation` Cleaning.

### Task 2 - paying is not leaving (FLR-004)
| Item | Change |
|---|---|
| `POST api/orders/{id}/departed` | **New.** `MarkGroupDepartedCommand`, permission `orders.create`, owner or a user with edit-any (same rule as every order change; another waiter gets 403). Only a Paid or Completed order (else 409 `InvalidStateTransition`). Releases only that group's chairs: Free, or Cleaning when `Floor.CleaningRequired`; link released with reason Departed. Repeating it is a no-op. Returns the order. |
| `POST api/tables/{id}/chairs/clean` | **New.** Body `{ "chairIds": [..] }`, permission `tables.operate`. Cleaning chairs become Free; a chair in any other status is refused (409). Returns the table. |
| Settling a bill (`POST api/billing/{id}/payments`) | Behaviour: with `Floor.ReleaseChairsOn = Departure` (default, BD-01) the group's chairs become **PaidSeated** and the links stay active; table stays Occupied, guest count counts only groups still being served. With `Payment` (or an order with no chairs) the chairs are released at once as before, link reason Paid. |
| Cancel order / void bill | Link released with reason Cancelled. |
| `TableStatus.Cleaning` | Derived by `TableOccupancy` when no group and no sitter remains and at least one chair is being cleaned. |
| `ReleasePaidSeatedGroupsCommand` (server-internal) | Sent by the new `PaidSeatedReleaseService` every 60 s: a Paid group whose last bill settled more than `Floor.PaidSeatedReleaseMinutes` ago is departed automatically; audited as `Order.GroupDeparted` with `Automatic = true`. |
| Realtime | New `GroupDeparted` event (`OrderId, TableId, TableCode, ChairIds, ChairNumbers`) to Admin, Manager, Cashier and Waiter (not Kitchen); `ChairStatusChanged` is published for every chair that changed. |
| Authorization matrix | Two lines added: `POST api/orders/{id:int}/departed`, `POST api/tables/{id:int}/chairs/clean`. |

### Task 3 - seating concurrency and named conflicts (FLR-010, FLR-022)
| Item | Change |
|---|---|
| Error `CHAIR_CONFLICT` (HTTP 409) | **New** code (`ErrorCodes.ChairConflict`). Returned by `POST api/tables/{id}/orders` and `POST api/orders/{id}/chairs` when a requested chair was taken first. `message`: "Chair T01-C3 was just taken. Pick another." (several chairs: "Chairs T01-C3, T01-C4 were just taken. Pick other chairs."). `data` = `ChairConflictDto { TableCode, ChairNumbers, ChairLabels, HeldByBillLetter }`. Older clients see a 409 with an unknown code; they treat it as a failed request and reload. State-dependent, so an Idempotency-Key is not kept for it. |
| `ChairDto` | New `TableCode` and read-only `Label` ("T01-C3", not serialized). |
| Seating `POST api/tables/{id}/orders` and `POST api/orders/{id}/chairs` | Behaviour: the table row is locked (`SELECT ... FOR UPDATE`, `IAppDbContext.LockTableAsync`) first, so two groups seated on one table at the same moment are processed one after the other. Different chairs both succeed (was a false 409 TABLE_NOT_AVAILABLE from the table row version); the same chair gives exactly one winner. |

### Task 4 - every dine-in group holds chairs; one seating path (FLR-002, FLR-017, FLR-019, FLR-020)
| Item | Change |
|---|---|
| `POST api/tables/{id}/seat` | **New** (`SeatPartyCommand`, permission `orders.create`, 201). Body `SeatPartyRequest { GuestCount, ChairIds?, ChairNumbers?, ReservationId?, WaitlistEntryId?, Notes? }`. Creates an empty **draft order** (its own bill letter) that holds the chosen chairs, or the lowest free ones, one per guest. With `ReservationId` the booking is marked Seated and its own reserved chairs may be taken; with `WaitlistEntryId` the entry is marked seated. Returns the order. |
| `POST api/orders` and `POST api/tables/{id}/orders` | Behaviour: a dine-in order that names no chairs is given the lowest-numbered **free** chairs, one per guest (a table with merged companions: at least one, up to its own free chairs). Fewer free chairs than guests: **409 `NOT_ENOUGH_CHAIRS`** ("Table T01 has only 2 free chairs for 3 guests ..."), nothing is created. An item whose `chairId` is not one of the order's own chairs: 400 validation error (also on append and replace-items; a takeaway order may carry none). `CreateOrderRequest.ReservationId` is new (set by the seating flow only). |
| Chair rules | A chair being cleaned is never given to a new group; a Reserved chair only to its own booking (message "Chair T01-C2 is reserved for Kumar. Choose another chair." as `BUSINESS_RULE`); PaidSeated/Occupied chairs give `CHAIR_CONFLICT`. |
| `POST api/reservations/{id}/seat` | Behaviour: a reservation that holds chairs now seats through SeatParty (the party has its own draft group on exactly its chairs, the table shows Ordering, owner = the user who seated it). A reservation without chairs is unchanged (table-level Occupied). Still requires the table to be Available. |
| `POST api/reservations/waitlist/{id}/seat` | Behaviour: **real seating** (was bookkeeping): needs enough free chairs (else `NOT_ENOUGH_CHAIRS`, the entry keeps waiting) and creates the group; no longer needs the whole table Available. |
| `POST api/tables/{id}/occupy` | Unchanged (table-level, no chairs). See the ruling in 32: clients should move to `/seat`. |
| Error `NOT_ENOUGH_CHAIRS` | New code, HTTP 409, state-dependent (no idempotency replay). |
| Bill reopen | Bug fix found on the way: reopening a requested bill of an order that holds chairs failed with `CONCURRENCY_CONFLICT` (`Chair.Occupy()` refuses AwaitingBill); `Chair.ReturnToOccupied()` does it now. |
| Desktop | The new-order screen shows the table chairs as tiles (state and tooltip, only Free ones selectable), preselects the lowest free chairs for the guest count and sends `ChairNumbers`; a `CHAIR_CONFLICT` or `NOT_ENOUGH_CHAIRS` answer keeps the cart, shows the server message and re-reads the chairs. |
| Authorization matrix | +1 line: `POST api/tables/{id:int}/seat`. |

### Task 5 - change chairs, leave early, move safely (FLR-003, FLR-008, FLR-011, FLR-016 part)
| Item | Change |
|---|---|
| `POST api/orders/{id}/chairs/change` | **New** (`ChangeOrderChairsCommand`, permission `orders.create`). Body `ChangeOrderChairsRequest { AddChairIds, RemoveChairIds, Reason (Moved=3 default, Left=4), RowVersion }`. Diffs the sets in memory: a chair named in both lists stays with its one link, the rest of Remove is released (link reason = Reason), the rest of Add is taken with the usual named `CHAIR_CONFLICT`. A group keeps at least one chair (else 409 `BUSINESS_RULE`, "Cancel the order, or mark the group as departed once it has paid"). Reason `Left` also lowers the guest count by the chairs released (minimum 1) and sends the chair to Cleaning when `Floor.CleaningRequired`. Needs the order to be active; owner or edit-any; stale `RowVersion` is `CONCURRENCY_CONFLICT`; an order another waiter has open for editing (last 5 minutes) is `ORDER_LOCKED`. The order row version moves on. Audited `Order.ChairsChanged`. |
| `POST api/orders/{id}/chairs` | Unchanged (`AssignChairs`, add only, `AssignOrderChairsRequest`). The plan wanted this route for the new command; it is taken by the Android client, so the new command lives at `/chairs/change`. |
| `POST api/orders/{id}/move` | Behaviour: `MoveOrderRequest.RowVersion` is **required**; goes through `LoadForChangeAsync` (owner or manager; another waiter gets 403), the edit-lock check and the row-version check; both tables are locked first (lower id first). It moves a group **between tables only**: the same table answers 409 `INVALID_STATE_TRANSITION` ("use change chairs") instead of orphaning a chair (FLR-003). Old links are released with reason Moved; the group takes the named chairs on the new table, or the lowest free ones, one per guest (`NOT_ENOUGH_CHAIRS` when short), so it never ends up without chairs. When the old table is left free, its merged companions are released with it (FLR-016, the move case only). |
| `POST api/orders/{id}/split`, `POST api/orders/merge` | Behaviour: ownership and the edit lock are enforced like every other order change (another waiter's order: 403; both orders for a merge). No contract change. |
| Authorization matrix | +1 line: `POST api/orders/{id:int}/chairs/change`. |

### Task 6 - draft holds expire (FLR-012, BD-02)
| Item | Change |
|---|---|
| `OrderChairs.HoldExpiresAtUtc` | Now **written** (column came with Phase39). A Draft dine-in order that holds chairs gets `now + Floor.DraftHoldMinutes` (default 20) on creation and on every draft change (items saved, guest count or notes, chairs added/changed/moved). Sending the order, cancelling it or releasing a chair clears it. A draft only holds when the Android "lock" flow made it, or it has dishes, or it already held: a party seated by `SeatParty` (empty draft, nobody has ordered) has no hold until the first dish is saved. |
| `ExpireDraftHoldsCommand` (server-internal) | Sent every 60 s by the new `DraftHoldExpiryService`. An expired **empty** draft is cancelled (cancel reason "Draft hold expired...", cancelled in the owning waiter's name, `OrderCancelled` event). A draft **with dishes** keeps its order and cart but gives up its chairs (link reason `Expired`) and its bill letter. Audited `Order.DraftHoldExpired` (`Automatic`), `ChairStatusChanged` per chair, table status event. |
| `POST api/orders/{id}/submit` | Behaviour: a dine-in draft whose chairs expired takes chairs again when it is sent: the same chairs if all are still free, otherwise the lowest free ones (same count); not enough free chairs answers 409 `NOT_ENOUGH_CHAIRS`, and a bill letter is assigned again. A draft that never had chairs (old data) is sent as before. The table row is locked first, like seating. |
| `CreateOrderCommand` | New optional parameter `SeatedParty` (set only by `SeatParty`); not part of the HTTP contract. |
| Authorization matrix | No change (no new route). |

### Task 7 - reservations hold real chairs (FLR-018)
| Item | Change |
|---|---|
| Migration `20261202111231_Phase40_ReservationChairs` | New table `ReservationChairs(Id, ReservationId, ChairId, StartTimeUtc, EndTimeUtc, Status, audit columns)`: FK to Reservations and Chairs (Cascade), unique `(ReservationId, ChairId)`, `CK_ReservationChairs_Status` (1-5). `CREATE EXTENSION IF NOT EXISTS btree_gist` (trusted extension since PostgreSQL 13: the database owner may create it; **installer/ops prerequisite**, add to docs/ops in Phase 21) and exclusion constraint `EX_ReservationChairs_ChairId_Window`: `EXCLUDE USING gist ("ChairId" WITH =, tstzrange("StartTimeUtc","EndTimeUtc") WITH &&) WHERE ("Status" = 1)`. Backfill (PL/pgSQL): one row per chair of every existing reservation (`ChairNumbersCsv` chairs, or every active chair of the table when none were named); a legacy double booking keeps the chair for the earlier reservation only. Ran on an empty database; **verify on a copy of real data in Phase 21**. `ChairNumbersCsv` stays (older clients). The constraint is in SQL only, not in the EF model. |
| `POST api/reservations`, `PUT api/reservations/{id}` | Behaviour: rows are written with the reservation; a party larger than the chairs chosen, or (no chairs chosen) than the table's seats, is 400 `VALIDATION_ERROR`; a chair already booked in an overlapping window is 409 `DUPLICATE` with the chairs named ("Chair R10-C2 is already booked during this time slot."). Two terminals booking the same chair at once: the database constraint decides, the loser gets the same named 409. A booking with no chairs holds every active chair of its table (as before it blocked the whole table). Update also checks that the chair numbers exist. |
| Cancel / no-show / seat / auto-release | The reservation's rows follow its status (only Booked rows count), so the chairs can be booked again. Releasing the Reserved chairs of an ending booking no longer frees chairs another Booked reservation holds right now (it used to free every Reserved chair of the table when no chairs were named). |
| Authorization matrix | No change. |

### Task 8 - privacy and history (FLR-024, FLR-025)
| Item | Change |
|---|---|
| Migration `Phase40_OrderChairsRestrict` | `OrderChairs.ChairId` FK Cascade -> **Restrict**: a chair that was ever allocated can no longer be deleted, so allocation history cannot vanish with it. No data change. |
| Capacity change (`PUT api/tables/{id}`) | Behaviour: seats above the new capacity are **switched off** (`Chairs.IsActive = false`, status Free), not deleted; growing again switches the same chairs back on before it adds new ones, so chair ids are stable. Still refused while any chair is in use or allocated (409 `INVALID_STATE_TRANSITION`); new: also refused (409 `BUSINESS_RULE`) while a Booked reservation holds one of the seats being taken away. Table, map and chair queries list active chairs only; an inactive chair cannot be seated, reserved or allocated ("does not have chair N"). |
| Realtime `TableStatusChanged` (audience All) | **No longer carries `OrderId` / `OrderNumber`** (fields stay in the contract and are always null). Clients that used them must read the table (`GET api/tables/{id}` or the map), which applies the masking rules. Android clients already refresh on every table event. The desktop map keeps the order it knew, forgets it when the table becomes Available/Cleaning/OutOfService, and reads the table once when a table becomes seated without a known order. |
| Authorization matrix | No change. |

### Task 9 - floor shows groups; client buttons (TC3, UX9, FLR-011)
| Item | Change |
|---|---|
| API | **No server change.** Clients now call `POST api/orders/{id}/departed`, `POST api/orders/{id}/chairs/change` (Reason `Left`, row version from the open order) and `POST api/tables/{id}/chairs/clean`. Client gating follows the server: `orders.create` (departed, release chair; the group's own waiter or a manager), `tables.operate` on Android / "can take orders" roles on Desktop (clean). |
| Contracts (not serialised) | `TableDto.SeatedSummary` ("3/4 seated · A B") and `TableDto.SummarizeSeating(...)`; `ChairDto.StatusIcon` (PaidSeated check, Cleaning clock); `ChairTapRouting.For(chair, currentOrderId)` -> `ChairTap` (open the group the server named, or "Occupied — Bill B" / "Paid, still seated — Bill B"). All `[JsonIgnore]`/static: the wire format is unchanged. |
| Android | Table card shows the seated summary; chair picker lists "Paid, still seated" in the legend, shows PaidSeated and Cleaning chairs with icon and label, an unreadable (another waiter's) occupied chair says "Occupied" + "Bill B" and can be tapped to read it; details page actions "Mark departed", "Release a chair" (sheet listing the group's chairs), "Mark chairs clean". `WaiterApi.MarkDepartedAsync / ChangeOrderChairsAsync / MarkChairsCleanAsync`. |
| Desktop | Table tile shows the seated summary and follows `ChairStatusChanged` events; table details show chair chips (label, state icon, bill) with tap routing and a per-chip Release for the group's own chairs, plus buttons Mark departed and Mark chairs clean. `IOrdersApi.MarkDepartedAsync / ChangeChairsAsync`, `IFloorApi.MarkChairsCleanAsync`. |

### Phase 4 summary (gate)
Migrations: `Phase39_ChairLifecycle`, `Phase40_ReservationChairs` (needs the `btree_gist` extension), `Phase40_OrderChairsRestrict`. New routes: `POST api/orders/{id}/departed`, `POST api/orders/{id}/chairs/change`, `POST api/tables/{id}/chairs/clean`, `POST api/tables/{id}/seat`. New error codes: `CHAIR_CONFLICT`, `NOT_ENOUGH_CHAIRS`. New background services: `PaidSeatedReleaseService`, `DraftHoldExpiryService` (60 s each). New events: `GroupDeparted`; `TableStatusChanged` no longer carries order identity. New settings: `Floor.ReleaseChairsOn`, `Floor.PaidSeatedReleaseMinutes`, `Floor.CleaningRequired`, `Floor.DraftHoldMinutes`. Backfill SQL (Phase39 orphan repair, Phase40 ReservationChairs) ran on empty tables only: verify on a copy of real data in Phase 21.

## Phase 5 — Joined tables and cross-table orders (Tasks 1-8)

### Task 1 - TableGroup aggregate (FLR-014, FLR-015 base)
| Item | Change |
|---|---|
| Migration `20261202122200_Phase41_TableGroups` | New `TableGroups(Id, PrimaryTableId FK Tables, PrimaryOrderId FK Orders null, Status 1 Active/2 Closed, OpenedAtUtc, ClosedAtUtc, xmin, audit)` with `CK_TableGroups_Status` and unique `IX_TableGroups_PrimaryTableId_Active` (one open group per primary); `TableGroupMembers(Id, TableGroupId FK cascade, TableId FK Tables restrict, IsPrimary, JoinedAtUtc, LeftAtUtc)` with unique `IX_TableGroupMembers_TableId_Active` on `TableId WHERE LeftAtUtc IS NULL` (a table is in at most one open group, as primary or member: no cycles, no duplicate joins); `Orders.TableGroupId` (FK Restrict, null). Backfill (`TableGroupBackfill.Sql`, idempotent): one group per primary table that has merged companions, members from `Tables.MergedIntoTableId`, the shared order only when the primary has exactly one active order, stale `TableJoins` deactivated. `TableGroupBackfill.UnresolvedSql` lists what a person must look at (several active orders on the primary, companions with no membership). Ran on empty tables in the migration and on seeded legacy rows in `TableGroupPersistenceTests`; **verify on a copy of a real database in Phase 21**. |
| Domain | `TableGroup` (Open, Join, Remove, AttachOrder, Close) owns the join rules; `Table.Merge` and `Table.Join` are deleted (one internal `EnterGroup` keeps `MergedIntoTableId`/`MergedTables`/status in step for older readers). `Order.TableGroupId`, `Order.AttachToGroup`. |
| Error codes (all 409) | `TABLE_HAS_OTHER_GUESTS`, `TABLE_GROUP_HAS_SEPARATE_ORDER`, `TABLE_RESERVED_SOON` (state dependent, not replayed by the idempotency middleware). |
| `POST api/tables/{id}/merge`, `POST api/tables/join`, `POST api/tables/unjoin`, `POST api/tables/{id}/unmerge` | Now run through `TableGroups` (Application). Behaviour: both merge and join open/extend a TableGroup and write the old `TableJoins` row; the join rules are TableGroup's (refusals now carry the new error codes instead of a bare 422); unjoin of a table that has no companions is a quiet success (the group already ended with its party, BD-03/FLR-006); unmerge is refused (409) while guests sit on the companion's chairs, and ends a group that is left with only its primary. A group closes (companions freed) whenever its primary table becomes Available, also when the old join command made it (FLR-006: the "active join" skip is gone). Merge keeps its two own manners: the primary must already be seated, and merging an already joined table is an error. |
| Authorization matrix | No change (no new route). |

### Task 2 - one command set; legacy routes mapped (FLR-015, FLR-021, MT6, MT9)
| Item | Change |
|---|---|
| Commands (Application) | `JoinTablesToGroupCommand(PrimaryTableId, TableIds, OverrideReservation)` -> `TableGroupDto`; `RemoveTableFromGroupCommand(TableId)` -> `TableDto`. Permission `tables.operate`; `OverrideReservation` additionally needs `tables.manage` (403 `FORBIDDEN` otherwise). They lock the tables involved in id order, then read and save; no new HTTP route (the old routes call them). |
| `POST api/tables/join` | Request gains optional `overrideReservation` (default false). Behaviour: refusals are 409 with `TABLE_HAS_OTHER_GUESTS` (occupied companion, chairs in use, a member or primary of another group), `TABLE_GROUP_HAS_SEPARATE_ORDER` (companion has an order, or the primary has two or more bills), `TABLE_RESERVED_SOON` (booking within 60 minutes), `TABLE_NOT_AVAILABLE` (out of service, cleaning, inactive), `INVALID_STATE_TRANSITION` (bill requested or paid party, closed group). Joining a table that is already a member is a quiet 200. |
| `POST api/tables/{id}/merge`, `unmerge`, `POST api/tables/unjoin` | Same rule set through the adapters. Merge keeps its two manners (primary must already be seated; merging an already joined table is an error). Unmerge keeps the seat-code and guest-count checks and is refused while guests sit on the companion chairs. |
| Contracts | `TableGroupDto`, `JoinTablesRequest.OverrideReservation`, `TableGroupChangedEvent`, `HubEvents.TableGroupChanged`. |
| Realtime | `TableGroupChanged { GroupId, PrimaryTableId, PrimaryTableCode, TableIds, TableCodes, PrimaryOrderId, Active }` to every terminal on join, remove and group end (party left, cancel, void, depart). `PrimaryOrderId` is always null (FLR-025: the public event names no order; read the table). `TableJoined` is still raised next to it for one release. |
| Authorization matrix | No change. |

### Task 3 - cross-table chairs and one order (FLR-005, MT1, MT2, MT4)
| Item | Change |
|---|---|
| Contracts | `ChairRef(TableCode, ChairNumber)`; optional `ChairRefs` on `CreateOrderRequest`, `CreateTableOrderRequest` (`POST api/tables/{id}/orders`) and `AssignOrderChairsRequest` (`POST api/orders/{id}/chairs`); `OrderDetailDto.ChairLabels` ("T01-C1", "T02-C6"); `OrderChairDto.TableCode` is now the chair own table; `TableDto.MergedTableIds`. All additive. |
| Chair resolution | A chair may come from any table of the order group: by `ChairIds`, by `ChairRefs`, or (old way) by bare `ChairNumbers`, which **always mean the table of the order** (back-compatible). A chair of a table outside the group is 400 `VALIDATION_ERROR` naming the table. Conflict, cleaning and reservation messages and the 409 `CHAIR_CONFLICT` data name each chair by its own table. |
| `POST api/orders`, `POST api/tables/{id}/orders` | A dine-in order without chairs takes the lowest free chairs of the primary table first, then of each joined table, one per guest (10 guests on T01 4 + T02 6 = 10 chairs); fewer free than guests is 409 `NOT_ENOUGH_CHAIRS`. The new order becomes the shared order of the group (`TableGroups.PrimaryOrderId`, `Orders.TableGroupId`). Opening a joined (member) table is refused with 409 `TABLE_NOT_AVAILABLE` whose data is the summary of the party order (never a second order); a member with an order of its own is 409 `TABLE_GROUP_HAS_SEPARATE_ORDER`; a second bill on a group whose party order is active or paid-but-seated is 409 `TABLE_NOT_AVAILABLE` with that order. |
| `GET api/tables`, `GET api/tables/{id}` | A joined table shows `CurrentOrderId`/`CurrentOrderNumber` of the party order (same masking as any table: another waiter does not see it) and no amount of its own (`RunningBillTotal`, `CurrentOrderTotal` are null: no double counting). Chairs of a joined table show the bill letter and order of the party. |
| Realtime | `ChairStatusChanged` is published per table with the table code of the chair that changed (it used to carry the code of the order table). |
| Table status | A primary table counts the chairs of its joined tables as its own when it decides between Occupied and Available/Cleaning, so a group is not freed while a companion chair is still taken. |
| Clients | Android: `ChairPicker` has a `Companions` parameter (one block per joined table, chairs shown as T02-C1, selection across tables; the details page loads the companions and locks chairs by id). Desktop: the chair chips of a primary table list every table of the group with qualified labels. The Android order builder (item chair tags) still shows only the primary table chairs. |
| Authorization matrix | No change. |
### Task 4 - serving table, group-wide release (MT1, MT5, FLR-006, FLR-016)
| Item | Change |
|---|---|
| Migration `Phase41_ServingTable` | `OrderItems.ServingTableId int NULL` (FK Tables, ON DELETE SET NULL, indexed) and `OrderItems.ServingTableCode varchar(10) NULL` (the code copied when the dish is added, so the KOT and the kitchen board read it without a join and keep it if the table is renamed). Nullable, no backfill. |
| Contracts | `OrderItemInput.ServingTableId`; `OrderItemDto.ServingTableId/ServingTableCode`; `KitchenTicketItemDto.ServingTableCode`; `KotLine.ServingTableCode`. All additive. |
| `POST api/orders`, `POST api/tables/{id}/orders`, `POST api/orders/{id}/items` | A dish may name the table of the group it is served at (the order table or a table joined to it); another table is 400 `VALIDATION_ERROR` ("not part of this order or the tables joined to it"). One KOT per batch and station either way: the dishes of both tables are on the same ticket. |
| KOT print / kitchen board | With dishes for two or more tables the thermal KOT lists them under `SERVE AT T01`, `SERVE AT T02` (dishes with no table under `ALL TABLES`); one table or none prints as before. Android ticket card shows a table chip per dish, the desktop KDS prefixes the line ("T02 - 6 x Idli"). |
| `POST api/orders/{id}/move` | Behaviour: an order whose guests sit on chairs of a joined table is refused (409 `INVALID_STATE_TRANSITION`, nothing moves): the guests of the joined tables get up first (`chairs/change`, reason Left); then the rest moves and the group ends with the table it leaves. A table that is a member or primary of a group is not a move target. |
| Settlement and departure | Pay (chairs PaidSeated), depart, cancel, void and the auto-depart sweep let go of the chairs of **every** table of the party and close the group (BD-03) once the primary shows Available. With `Floor.CleaningRequired`, the group ends only when the chairs of every table are marked clean (`POST api/tables/{id}/chairs/clean` on a joined table judges the group on its primary). |
| Authorization matrix | No change. |

### Task 5 - combining orders with a preview (FLR-007, MT7, BD-27)
| Item | Change |
|---|---|
| Migration `Phase41_Consolidations` | New `OrderConsolidations(Id, SourceOrderId, TargetOrderId, ByUserId, Reason, ItemsMoved, TicketsMoved, AtUtc, audit)` (FKs to Orders, Restrict, indexed) and `Orders.ConsolidatedIntoOrderId` (self FK, Restrict, filtered index). No backfill. |
| `GET api/orders/consolidation-preview?targetOrderId=&sourceOrderIds=` | New, policy `orders.create`, any order the caller may change (own orders; a manager any). Answers `ConsolidationPreviewDto`: sources (order, table, waiter, guests, lines), lines and dishes that would move, the kitchen tickets that would move with their status, open bills of the target, guests and subtotal afterwards, `Warnings` (tickets already cooking stay on the kitchen screen with their number; a source table is freed; a source taken by another waiter), `CanConsolidate` / `BlockedReason` (a draft, a billed or paid order, a payment), and `RowVersions` of every order read. An order the caller may not change is 403; nothing is written. |
| `POST api/orders/consolidate` | New, `orders.create`, idempotent. Body `ConsolidateOrdersRequest { TargetOrderId, SourceOrderIds[], RowVersions{orderId: version}, Reason }`: versions of the target and every source and a reason (up to 300 characters) are required (400). Moves lines (keeping batch), tickets (keeping their numbers; `MergedFromOrderId` set) and chairs of each source to the target, adds the guests, writes one `OrderConsolidations` row per source and cancels the source with `ConsolidatedIntoOrderId` set. 403 when any order is another waiter's and the caller is no manager (nothing changes); 409 `CONCURRENCY_CONFLICT` on a stale version; 409 `ORDER_LOCKED` for a draft, billed, paid or paid-into order. No stock call, no kitchen cancel. |
| `POST api/orders/merge` (BD-27) | Now a thin wrapper over the consolidation command (reason fixed, no versions required): same safety rules, same result shape; the response carries `Deprecation: true`. It answers 410 in the release after this one. |
| Authorization matrix | +2 lines (`POST api/orders/consolidate`, `GET api/orders/consolidation-preview`). |
| Clients | Android: "Combine orders" button on an active order opens a sheet that lists the other active orders, shows the preview (lines, tickets, guests, warnings or the blocked reason) and posts only on "Combine orders" with a reason. Desktop: the same on the table details (`CombineCommand`, `TogglePickCommand`, `ConfirmCombineCommand`). |

### Task 6 - joined tables on the map; unmerge safety (MT3, MT8)
| Item | Change |
|---|---|
| `TableDto` (`GET api/tables`, `GET api/tables/{id}`) | New additive fields `TableGroupId`, `GroupTableCodes` (every table of the party, primary first), `IsGroupPrimary`, `GroupOrderNumber` (the shared order number; null where the viewer may not see that order: the fact that two tables are joined is public, the order is not). `JoinBadgeText` (not serialised) = "G3 · #1001 · with T02", the same text everywhere. Every joined table keeps its own `Capacity`, chairs and `OccupiedChairCount`; on the map and on a joined table details `GuestCount` is the number of guests at its own chairs; the primary details carry the whole party; a joined table never shows the amount (`RunningBillTotal`, `CurrentOrderTotal` are null). |
| Floor summary (`GET api/tables/overview`) | No change in code: a joined table row has no guests and no amount, so a party of ten with its order is counted once (pinned by `FloorSummary_JoinedTables_CountOrderOnce`). |
| Unmerge | `POST api/tables/{id}/unmerge` and the group remove are refused with 409 `INVALID_STATE_TRANSITION` while guests sit on the table chairs (Task 2 rule, now pinned for both routes); the way out is "Release a chair" (`chairs/change`, Left). |
| Clients | Android table card shows the badge (replacing the plain "Merged with" chip when the table is in a group), the floor-plan tile title carries it, details, map and builder pages reload on `TableGroupChanged`. Desktop tile (map and list view) shows the badge, the details banner reads "Joined tables · G3 ...", and the map refreshes on `TableGroupChanged`. |
| Authorization matrix | No change. |

### Task 7 - no equal-share order split (FLR-009, STK-011, BD-28)
| Item | Change |
|---|---|
| `POST api/orders/{id}/split` | `SplitOrderMode.EqualShare` (value 2, kept in the enum: append-only) is **refused**: 400 `USE_BILL_SPLIT` "...Request the bill and split the bill equally instead." Nothing is created or rewritten. `ByChair` and `SelectedItems` are unchanged. The equal split of a bill (`api/billing/{id}/split`) is the way to share a bill. |
| Migration `Phase41_ShareLines` | `OrderItems.IsShareLine boolean NOT NULL DEFAULT false`. Backfill (`ShareLineBackfill.Sql`, idempotent): `ItemName LIKE 'Equal Share %/% (Order #%)'` becomes a share line. Ran on an empty table in the migration and on a seeded row in `EqualShareTests`; **verify on a copy of a real database in Phase 21**. |
| Share lines | `OrderStock.RestoreAsync` / `DisposeAsync` skip them: cancelling an order or voiding a bill that holds one no longer puts phantom portions back on the stock count (it never took any). The dashboard top items and the item sales report leave them out (no "Equal Share 1/3" rows). The category report still counts their value under their template dish category (their amount is real bill money). |
| Domain | `Order.ReplaceActiveItemsWithSingleLine` is deleted (only the equal split used it). |
| Contracts | New error code `USE_BILL_SPLIT` (400). |
| Authorization matrix | No change. |

### Phase 5 summary (gate)
Migrations: `Phase41_TableGroups` (+ idempotent backfill), `Phase41_ServingTable`, `Phase41_Consolidations`, `Phase41_ShareLines` (+ backfill). New routes: `GET api/orders/consolidation-preview`,
`POST api/orders/consolidate`; `POST api/orders/merge` deprecated (`Deprecation: true`, 410 next release); `POST api/tables/join` takes `overrideReservation`. New error codes (409 unless
noted): `TABLE_HAS_OTHER_GUESTS`, `TABLE_GROUP_HAS_SEPARATE_ORDER`, `TABLE_RESERVED_SOON`, `USE_BILL_SPLIT` (400). New event: `TableGroupChanged` (no order id). New contract fields: `ChairRef`/`ChairRefs`,
`OrderDetailDto.ChairLabels`, `OrderItemInput/Dto.ServingTableId`, `ServingTableCode` (item, ticket line, KOT line), `TableDto.TableGroupId/GroupTableCodes/IsGroupPrimary/GroupOrderNumber/MergedTableIds`.
Behaviour: one TableGroup per party (unique open membership), join rules only in the domain, one shared order with chairs on every table, group ends with the party (BD-03), the equal
split of an order is gone (BD-28). Authorization matrix +2 lines. Backfill SQL ran on empty tables and seeded rows only: **verify on a copy of real data in Phase 21**.
Not done: Android order builder shows only the primary table chairs; the cancellations report lists chair numbers without their table.

## Phase 6 — Orders, drafts, supplemental ordering (Tracks A and B, merge step)
Track A (server) commits `4860b50`, `038d6b4`, `80982f9`; Track B (clients) `c838c92`, `4958336`, `cb8c3f1`, `bc1fa16`; merge `4fe7250` / `52c2f88`; merge-step client wiring `64185af`; Task 6 `1b8ac13`.

### Server (Track A)
| Area | Change |
|---|---|
| Migration `Phase42_SupplementalOrders` | `Orders.ParentOrderId integer NULL`, FK to `Orders` (Restrict), filtered index `IX_Orders_ParentOrderId` (`ParentOrderId IS NOT NULL`). No backfill (no old order is a supplemental order). The `Phase41_` names stay taken by Phase 5. |
| `POST api/orders/{id}/submit` | `[Idempotent(KeyOptional = true)]`: with an `Idempotency-Key` the first answer is stored and replayed (`Idempotent-Replayed: true`); without one it behaves as before. New `IdempotentAttribute.KeyOptional`. |
| `POST api/orders/{id}/withdraw-bill` | New. Body `WithdrawBillRequest { Reason, RowVersion }` (order row version). Policy `orders.create`; allowed for the order's owner (or any waiter with `AllowAnyWaiterToEditOrders`) or `billing.operate`; 409 `BILL_CLAIMED` while another counter holds the claim (a manager takes over, audited). Only while the bill is Open and unpaid (split bills: every part). 200 order detail (status back in the kitchen band, bill voided, chairs Occupied). Errors: 400 `VALIDATION_ERROR`, 403, 404, 409 `INVALID_STATE_TRANSITION` (no bill request), `INVOICE_FINALIZED`, `BILL_CLAIMED`, `CONCURRENCY_CONFLICT`. Optional key. Audit `Order.BillWithdrawn`. Realtime: existing `BillUpdated`/`Reopened`, `OrderUpdated`/`BillReopened`. |
| `POST api/orders/{id}/supplemental` | New, `[Idempotent]` (key required). Body `AppendOrderItemsRequest`. Parent must be Paid/Completed, or Billed with a payment; `ParentOrderId` always points at the order that started the visit. Owned by the parent's waiter, copies guests/customer. Dine-in fully paid: the party must still sit; its chairs move to the new order, same bill letter, shown "Bill A+". Part paid: shares the table, no chairs, no letter. 201 detail of the new order. Errors 400, 403, 404, 409 chair/stock/concurrency, 422 `BUSINESS_RULE` (order still open / party left). Audit `Order.SupplementalCreated`. Authorization matrix +2 lines. |
| `POST api/orders/{id}/items` | Refusals by state, all 409 with `AppendConflictDto` as error data: `WITHDRAW_BILL_FIRST` (bill requested), `INVOICE_FINALIZED` (Billed, nothing paid), `ORDER_PAID` (part paid, Paid, Completed), `ORDER_LOCKED` (cancelled, or another user edits). State-dependent: not stored for replay. A keyed request that lost a race (`CONCURRENCY_CONFLICT`) is run once more in a new transaction (`ConflictRetryBehavior`); after that the 409 carries `AppendConflictDto { Reason = "changed" }`. |
| Edit lock (SEC-004) | `OrderSteps.LoadForChangeAsync` refuses 409 `ORDER_LOCKED` when another user holds the lock (5 min, `OrderSteps.LockTtl`) for every change: replace items, update, submit, transfer, chairs, departed, consolidate (+ preview), move, split, append, cancel order, cancel item. `orders.edit.any` overrides, audited `Order.LockOverridden`. |
| Contracts | `AppendConflictDto { OrderRowVersion, Reason, CurrentItemsCount }`, `AppendConflictReasons` (`changed`, `locked`, `bill_requested`, `invoice_finalized`, `paid`, `closed`), `WithdrawBillRequest`; `OrderDetailDto.ParentOrderId/ParentOrderNumber`, `OrderSummaryDto.ParentOrderId`; error codes `WITHDRAW_BILL_FIRST`, `INVOICE_FINALIZED`, `ORDER_PAID`. `AppendConflictDto` replaces `OrderDetailDto` as the error data of an append 409 (no client read the old data). |
| Application / Domain | `WithdrawBillRequestCommand`, `CreateSupplementalOrderCommand`, `ConflictRetryBehavior` + `IRetryOnConflict`, `OrderSteps.AppendConflict`; `Order.ParentOrderId` / `MarkSupplementalOf`, `Chair.ResumeOrdering()`. No enum value added, no status added; 07 has the withdraw trigger and the append-by-state table. |

### Clients (Track B: drafts)
| Area | Change |
|---|---|
| Contracts (additive) | Namespace `HotelPOS.Contracts.Drafts`: `DraftKind`, `DraftKey` (`StorageId`, factories, `FromLegacy`), `DraftState`, `DraftSummary`, `DraftTerms`, `PendingSendKind`, `DraftRecoveryResult`, `DraftRecoveryOutcome`. `TableDto.OccupancyStamp` (string, empty = unknown; computed in `TableMapping` from `OccupiedAt`/`UpdatedAt`, no migration). |
| Android storage | Keys `hotelpos.draft2.<DraftKey.StorageId>` (`<user>.<Kind>.<tableId>.<groupId>.<letter>.<orderId>.<localId:N>`); `WebDraft` gains key, table code, order number/type, bill letter, chairs, customer/delivery fields, occupancy stamp, pending kind, last error, needs-review, edits-held-order. Old `hotelpos.draft.<n>` moved on first read. Builder query parameters `draft` and `bill`. |
| Desktop storage | `%LocalAppData%\HotelPOS\<profile>\drafts\<StorageId>.json`; `LocalDraft` gains the same fields plus `PendingRequest`, `PendingIsAppend`. Old `table-<n>.json` moved on first read. `ILocalDraftStore` keyed (`Load(DraftKey)`, `List(userId)`, `HasDraftForTable`, `Save`, `Delete`, `TrySave`, `TryDelete`). `OrderBuilderContext.DraftId`. |
| Behaviour | Drafts per user + kind + target; stale new-order drafts asked about (DRF-005); Unsent / Waiting for confirmation / Failed with Retry and Check status on both clients (`DraftRecovery`, `LocalDraftRecovery`, `DraftList`, `DraftListViewModel`); Hold and Send have their own keys; Android edits a held order with `PUT /items` + `POST /submit`. Existing endpoints newly used: `GET api/orders/by-key/{key}` (desktop), `PUT api/orders/{id}/items` and `POST api/orders/{id}/submit` (Android). |

### Merge step (clients use Track A's server work)
| Area | Change |
|---|---|
| Error data | Both clients keep a refusal's data as raw JSON (`ApiResult.ErrorData`, `ErrorDataAs<T>()`); Android `WebApiClient.ReadAsync` reads a non-2xx body as `ApiResponse<JsonElement>` (failure `Data` was never set there), desktop `ApiClient.ReadAsync` additionally parses it beside the typed envelope. |
| Shared words | `Contracts.Presentation.OrderWorkspace`: refusal texts for the five append codes, `SupplementalLabel` ("Bill A+"), `KotTitle` ("KOT #001"), `Batches`, `Header`, `ExistingSubtotal`, `CombinedEstimate`; record `ExistingBatch`. |
| Client API | Android `WaiterApi.SubmitOrderAsync(orderId, key?)`, `WithdrawBillAsync`, `CreateSupplementalOrderAsync`; desktop `IOrdersApi.SubmitAsync(id, idempotencyKey)` (signature changed), `WithdrawBillAsync`, `CreateSupplementalAsync`. Both clients now send an `Idempotency-Key` on submit (one key per Submit and its retries). |
| Builders | Append refusal banner keeps the cart: Review & resend (re-reads the order, resend is a new key), Withdraw bill request with a reason (order's waiter or `billing.operate`, version from `AppendConflictDto`), Send as Bill A+ (supplemental, key kept until a definite answer), manager reopen text for a finalized invoice. A builder opened on a Paid/Completed order sends to `supplemental` directly. |
| Table details | Android actions `withdraw-bill` (reason sheet) and `add-supplemental`; desktop `WithdrawBillCommand`, `AddSupplementalCommand`. |
| Task 6 (AO2) | Append mode on both clients shows the order header, "Already ordered" per KOT (read-only, ticket status), "New items" (editable cart), Already ordered / New items / Combined (estimate); no combined line for a supplemental order. |
| Authorization matrix | No change in the merge step (no new route). |

## Phases 7-11 (code-only integration, 2026-12-03; all UNTESTED)
Source notes: `evidence/p7-notes.md` ... `p11-notes.md`, `p9-10-merge-notes.md`. Everything here is coded and compiles; no test was written or run.

### Migration
One migration for all five phases (a model snapshot cannot be staged phase by phase, so it was not split):
`Restaurant_Pos/src/HotelPOS.Infrastructure/Persistence/Migrations/20261203072655_Phase43_Phases7to11` (name reserved range Phase43-46; Phases 12/16/17/18 use Phase47+).
Created with `dotnet ef migrations add Phase43_Phases7to11 --project src/HotelPOS.Infrastructure --startup-project src/HotelPOS.Api --output-dir Persistence/Migrations`. **Not applied to any database.** Backfill SQL from the notes is hand-added at the end of `Up`. `Down` drops everything (backfilled data is lost with the columns).

| Phase | Schema in the migration |
|---|---|
| 7 | none (`MenuItem.Code` is the short code) |
| 8 | tables `KitchenVoidTickets` (unique `SlipNumber`, idx `KitchenOrderId`, `(PreparationStationId, CreatedAt)`), `KitchenOrderAmendments` (`CK_KitchenOrderAmendments_Kind` 1..4, idx `KitchenOrderId`, `OrderItemId`, `KitchenVoidTicketId`); `KitchenOrders` + `TableLabelAtCreate`, `ChairsLabelAtCreate`, `WaiterNameAtCreate`, `RecallCount` (default 0), `LastRecallReason`, `LastRecalledAt`, `UncollectedNotifiedAt`, `CollectedBy`; `PrintLogs` + `OriginalFlag` (null), `IsAutoPrint` (default false); `CK_PrintLogs_DocumentType` and `CK_DocumentTemplates_DocumentType` widened to `IN (1,2,3,4)` (KotAmendment = 4). Backfill: header snapshot of open tickets (status 1-4) from Orders/Users/Tables. Index `(DocumentType, DocumentId, IsAutoPrint)` suggested in the note is NOT in the model and was not added. |
| 9 | `MenuItems.RequiresPreparation` bool NOT NULL default true; `Payments.ReceiptPrintStatus` int NOT NULL default 0. No backfill needed. |
| 10 | `Payments.IsReversal`; `Bills.SellerSnapshotJson` (jsonb), `SplitOriginalGrandTotal` numeric(18,2); `BillItems.HsnSac` varchar(10), `ItemDiscountAmount` numeric(18,2) default 0, `ItemDiscountReason` varchar(300); `PaymentMethods.Verification` int default 0; `CashShifts.ClosingSnapshotJson` (jsonb), `ReopenCount`; tables `CashShiftRevisions` (unique `(ShiftId, Revision)`), `CashAdjustments` (idx `ShiftId`, `At`), `CashShiftMethodCounts` (unique `(ShiftId, PaymentMethodId)`). Backfill: HSN from menu items; one `CashAdjustments` row per closed/handed-over/force-closed shift with non-zero variance. No backfill for `SellerSnapshotJson` / `ClosingSnapshotJson` (old rows keep live values). |
| 11 | `MenuItems.ManuallyUnavailable` bool NOT NULL default false (backfill `WHERE IsAvailable=false AND (StockMode=0 OR StockRemaining>0)`); `MenuItemPortions.StockUnitsPerPortion` numeric(9,3) default 1; `CK_StockMovements_Type` -> `BETWEEN 1 AND 7` (`PreparedCancelled = 7`). |

Seeded without SQL (`DbSeeder`, first start): P8 settings `Kitchen.DelayMinutes`, `Kitchen.PickupReminderMinutes`, `Kitchen.AllowCounterHandover`, `Kitchen.RecallNeedsApproval`, permissions `kitchen.handover` / `kitchen.recall` granted once to default roles (NotForAdmin); P10 settings `Cash.SharedDrawer`, `Cash.RequireShiftForNonCash`, `Cash.AttributionCutoverUtc` (**must equal the deploy time, not an old dev-DB value**), `Billing.InvoiceResetPeriod`, `Business.TimeZoneId`; P11 `Billing.DefaultTaxId` (Int, 0 = none, public).

### Routes
| Phase | Route | Notes |
|---|---|---|
| 7 | `GET api/waiter/home` -> `WaiterHomeDto`; `GET api/waiter/frequent-items` -> `FrequentItemDto[]` | roles Admin/Manager/Waiter; non-waiter sees only own orders; caps 100 groups/held, 200 tickets; frequent = last 7 days, top 12 |
| 8 | `POST api/kitchen/orders/{id}/handover` (`kitchen.handover`, setting `Kitchen.AllowCounterHandover`); `POST api/orders/{id}/items/{itemId}/amend` (Cancel, QtyReduce, NoteFix, ModifierFix); `GET api/print/kot/pending` (`kitchen.view`); `GET api/print/kot-amendment/{voidTicketId}` (+ `.pdf`, `POST .../copies`) | |
| 8 changed | `POST api/kitchen/orders/{id}/recall` optional body `RecallRequest` (no body = legacy reason; policy `kitchen.recall`); `POST api/orders/{id}/serve` optional body `ServeOrderRequest`, now Manager/Waiter only (owning waiter or Manager); `ReserveCopyRequest.AutoPrint` (409 while another terminal holds an automatic copy within 2 min) | breaking for non-owner/Cashier/Admin callers of serve |
| 9 | `GET api/cashier/workspace` (Admin/Manager/Cashier, read-only, 100 rows per list); `POST api/billing/combine` (`CombineBillsRequest {BillIds}`, 2..6 ids, `billing.operate`); `POST api/billing/payments/{paymentId}/receipt-print` (`RecordReceiptPrintRequest {Status}`) | |
| 10 | `POST api/billing/{id}/payments/reverse` (`ReversePaymentRequest`, Idempotency-Key required, A/M/C like refunds); `PUT api/billing/{id}/items/discount` (`SetItemDiscountRequest`) | |
| 10 changed | payments and refunds need the signed-in cashier's open shift for every method (`SHIFT_REQUIRED`, `SHIFT_BELONGS_TO_OTHER_CASHIER` 409; request fields `WithoutShift`, `NoShiftApproval`); refund day scope = Today; reopen of a Finalized bill needs a reason; predefined discount above cashier cap needs approval; `POST .../split` accepts `Lines [{BillItemId, Quantity}]`; `[Idempotent(KeyOptional)]` on shift movements and day-end collections | |
| 11 changed | `POST api/import/preview` and `apply` accept form field `resetStock` (default false); new `GET api/import/menu-export?includeStock=false` (CSV, `import.run`) | |
`authorization-matrix.txt` edited by each phase (P7 2 lines, P8 7 lines + serve `AMW-C` -> `-MW--`, P9 3, P10 2, P11 1). `AuthorizationMatrixTests` must be run against it.

### Contracts (additive unless stated)
- P7 `Contracts/Orders/WaiterHomeContracts.cs`: `WaiterHomeDto`, `WaiterTicketDto`, `WaiterAvailableTableDto`, `FrequentItemDto`.
- P8 `KitchenTicketDto` + `BillLetter, ChairsLabel, NowAtTableCode, PrepSeconds, IsDelayed, AmendmentCount`; `KitchenTicketDocument` + `NowAtTableCode, SlipKind, SlipNumber, AmendmentLines`; `PendingKotDto`, `KotAmendmentLine`, `AmendItemRequest`, `HandoverRequest`, `RecallRequest`, `ServeOrderRequest`, `KitchenAmendmentDto`; enum `AmendKind`; `PrintDocumentType.KotAmendment = 4`; `NotificationKind` appended `TicketRecalled, TicketUncollected, TicketAmended`; permissions `kitchen.handover`, `kitchen.recall`.
- P9 `CashierWorkspaceDto`, `CounterTicketDto`; `PaymentDto.ReceiptPrintStatus`; enum `ReceiptPrintStatus` (0 NotRequested, 1 Printed, 2 Failed); `MenuItem` DTOs/requests `RequiresPreparation` (update nullable: null keeps).
- P10 new response fields `PaymentDto.IsReversal/CanReverse`, `BillItemDto.HsnSac/ItemDiscountAmount/ItemDiscountReason`, `BillDetailDto.ItemDiscountAmount/IsInterState/SplitOriginalGrandTotal`, `PaymentMethodDto.Verification`, `ShiftPaymentRowDto.PaymentMethodId`, `ShiftReportDto.MethodReconciliations/Adjustments/Warnings/FromSnapshot`; request fields `Close/HandOver/ForceCloseShiftRequest.MethodReconciliations`, `SavePaymentMethodRequest.Verification?`; error `PAYMENT_NOT_REVERSIBLE` (409); approval actions `no-shift`, `payment-reverse`; audit `Payment.Reversed`, `Bill.ItemDiscounted`; bill change type `PaymentReversed`. `IAppDbContext` gained `CashShiftRevisions`, `CashAdjustments`, `CashShiftMethodCounts`; `IShiftLocks.LockOpenShiftsOfDeviceAsync`.
- P11 `CancelOrderRequest.Disposition`, `CancelOrderItemRequest.Disposition` (`StockDisposition?`, null = by kitchen progress); `MenuItemDto/MenuEntryDto/StockOverviewRowDto.ManuallyUnavailable`; `StockShortageDto` (Data of the BUSINESS_RULE error when a send is short: all short dishes); `StockMovementType.PreparedCancelled = 7`; `StockLevelDto`, `MenuStockPatch`; `ImportPreviewDto.StockCountsDiffer`; `MenuImportColumns.Headers`; `SettingKeys.DefaultTaxId`.

### Realtime events
P8: `KitchenTicketRecalled`, `KitchenTicketAmended`, `KitchenTicketHandedOver`, `KitchenTicketUncollected` (reminder service every 60 s), order event `ItemAmended`; Manager and Admin now receive `KitchenTicketCreated/Updated`. P11: `StockChanged` (`StockChangedEvent { MenuVersion, Levels[] }`, audience All, queued just before `MenuChanged`; `MenuChanged` still sent, so old clients keep working; clients patch in place only when exactly one version behind). Cashier workspace lists refresh on payment/bill/handover/uncollected events and every 60 s.

### Behaviour changes
- P7: waiter home is one projection query filtered by `Order.WaiterId == me`; Continue order goes straight to the builder.
- P8: serve/pickup policy (owning waiter or Manager; never Admin/Cashier/Kitchen); counter handover for takeaway/delivery; recall needs reason (+ manager approval by setting); amend writes `KitchenVoidTicket` + `KitchenOrderAmendment`, stock restored for New/Accepted and written off for Preparing/Ready; ticket header frozen at creation; PRN-002 original/duplicate decided at reserve time by Printed/in-flight copies; auto-print claim window 2 min, pending feed look-back 6 h; Android KDS reload 60 s.
- P9: no-kitchen items (`RequiresPreparation=false`) make no ticket; an all-no-kitchen order is served at once; combine bills (all Open, unpaid, one live bill per order, not split orders); receipt print outcome reported to the server by the desktop print queue; "Bill changed - review the new total" message on a 409.
- P10: shift attribution (see changed routes); expected cash counts only the CASH method; Z snapshot frozen at close; refunds counted on their own day in daily/hourly/monthly sales and the dashboard; `CashAdjustment` per variance and per reopen; payment reversal (Finalized bill, full remaining amount, negative `IsReversal` row, not a credit note); split by quantity with own round-off; line discount before bill discount (part of `DiscountShare`, not `DiscountAmount`); inter-state invoices print one IGST row per rate; seller + HSN snapshots; invoice month/period follow `Business.TimeZoneId`; `Billing.InvoiceResetPeriod` Calendar (default) or FinancialYear, generator skips used numbers.
- P11: cancel disposition by kitchen progress (BD-21), atomic deterministic stock reserve listing all shortages, tracking-off ledger row, hand switch-off (`ManuallyUnavailable`) separate from count-based sold-out; import: blank Tax on a NEW dish uses `Billing.DefaultTaxId` else refused, stock columns ignored for dishes with a count unless `resetStock`, "Available = Yes" never overrides a hand switch-off, undo writes one `Adjustment` row "Import #N undone" (no ledger deletes).

## Phases 16, 17, 18 (code-only integration, 2026-12-03; all UNTESTED)
Source notes: `evidence/p16-notes.md`, `p17-notes.md`, `p18-notes.md`. Merged in order p16, p17, p18 (three merge commits, no textual conflicts; the conflict list the integration brief expected did not materialise because the three branches edited disjoint hunks). Whole solution builds with 0 errors. No test was written or run.

### Migration
`Restaurant_Pos/src/HotelPOS.Infrastructure/Persistence/Migrations/20261203085127_Phase47_PerfRealtimeReports` (`Phase47_PerfRealtimeReports`), one migration for the delta of the three phases. Created with
`dotnet ef migrations add Phase47_PerfRealtimeReports --project src/HotelPOS.Infrastructure --startup-project src/HotelPOS.Api --output-dir Persistence/Migrations` from `Restaurant_Pos`. **Not applied to any database.** `has-pending-model-changes` = no changes after creation.
| Phase | Schema |
|---|---|
| 16 | index `IX_KitchenOrders_Status_CreatedAt` on `KitchenOrders("Status","CreatedAt")` (PF3, kitchen board without a station filter) |
| 17 | none |
| 18 | `PrintLogs.ReprintReason` varchar(300) NULL; index `IX_Bills_FinalizedAt` on `Bills("FinalizedAt")` |
Backfill `UPDATE "Bills" SET "FinalizedAt" = "SettledAt" WHERE "FinalizedAt" IS NULL AND "SettledAt" IS NOT NULL` was NOT added (ruling in 32): p18 calls it optional, reports use `COALESCE(FinalizedAt, SettledAt)` so they do not need it, and writing a settle time into an invoice-time column was not shown to be correct for old data. Revisit in Phase 21 on a copy of real data.
Name `Phase47` is the first of the reserved range; `Phase48+` stays reserved for Phase 12 (security, worktree p12, not merged).

### Routes
| Phase | Route | Notes |
|---|---|---|
| 18 | `GET api/reports/outstanding` -> `OutstandingBillRowDto` rows (`reports.view`, A M; JSON/CSV/XLSX/PDF) | open bills and issued invoices with a balance, created before the window ends, oldest first |
| 18 | `GET api/print/failures` (all roles, scoped to the caller's terminal; managers may pass `deviceId` / `allDevices`) -> `PrintFailureDto[]` | Failed copies and copies still Reserved after 2 min, last 7 days |
| 18 | `POST api/print/drawer` (A M C, body `DrawerOpenRequest {Reason}`) | audit `Cash.DrawerOpened` |
| 18 changed | all sales reports, GST routes, dashboard: sales recognised on the invoice (finalize) business day, unpaid issued invoices included; `GET api/reports/payments` Refunds columns exclude reversals; `POST api/print/kot/{id}/copies` and `kot-amendment/{id}/copies` accept `IsReprint`/`Reason` | |
| 17 | hub connection accepts `?stationId=N` or header `X-Station-Id`; new hub method `GetSyncState()`; `GET api/orders/by-key/{key}` (Phase 6 route; the P17 note calls it by-request) is now also called by Android on restore | |
`authorization-matrix.txt`: +3 lines (P18), P16/P17 none. Run `AuthorizationMatrixTests` against it.

### Contracts
- P17 `Contracts/Realtime/RealtimeSequence.cs` (`SyncMarkEvent {Epoch, Sequence, EventName, Resync, OccurredAtUtc}`, `SyncState {Epoch, Sequence}`, `SequenceGapDetector`, `SequenceVerdict`), `Contracts/Realtime/RefreshCoordinator.cs`; `RealtimeEvent` base record + optional `Sequence` (long?) and `Epoch` (string?); `HubEvents.SyncMark`, `HubMethods.GetSyncState`, `HubRoutes.StationQuery/StationHeader`.
- P17 `IIdempotencyStore.ReleaseOrphansAsync(DateTime, CancellationToken)` (default interface method); `SignalRRealtimeNotifier` and `RestaurantHub` take an optional `RealtimeSequencer` (new singleton `Api/Hubs/RealtimeSequencer.cs`); Desktop `RealtimeResyncEventArgs`, `ISafetyPolled`.
- P18 `OutstandingBillRowDto`; `PaymentSummaryRowDto.Reversals/ReversalAmount`; `DayEndSummaryDto.CashAdjustmentsTotal/Adjustments/Reconciliation`, `DayEndAdjustmentRowDto`, `DayEndReconciliationDto`; `PrintFailureDto`, `PrintFailures` constants; `DrawerOpenRequest`; `ReserveCopyRequest.IsReprint/Reason` (record fields appended); `PrintLogDto.ReprintReason`; `KitchenTicketDocument.ReprintReason`; `ReceiptDocument.IsCash`; `PrinterProfile.OpenDrawer/DrawerPin` (terminal settings only); `TemplateLimits.KotReprintLabel`; `ReportKeys.Outstanding`; `ProfitLossStatement.Compose(..., cashAdjustments = 0)`; audit action `Cash.DrawerOpened`; `AuditActions.PrintedCopy` entries carry `Reason`.
- P18 Desktop interfaces: `IPrintApi.GetFailuresAsync/RecordDrawerOpenedAsync`, `IPrintQueue.Printers`, `IPrinterProfiles.ForKotStation`, `IDocumentPrinter.PrintForStationAsync/OpenDrawerAsync/CanOpenDrawer`, new `IPrinterStatusProbe`, `IPrintFailureTracker`; `PrintException` no longer sealed (`PrintUncertainException`). `settings.json` key `KotPrinters` (no UI).
- P16 none in contracts; configuration `Performance:SlowQueryMs` (default 100, 0 = off); Desktop `settings.json` `PerformanceTrace` (or env `HOTELPOS_PERF_TRACE=1`).

### Realtime events
P17: `SyncMark` sent to ALL connections after every event, in order (the notifier serialises number + send + mark, 5 s send timeout; a lost send sets `Resync` on its mark). Event payloads derived from `RealtimeEvent` carry `Sequence` and `Epoch`. Clients run `SequenceGapDetector`; a hole, a changed epoch or `Resync` raises the same refresh as a reconnect. No other event was added by P16/P18; the notifier keeps Phase 11's `StockChanged` and Phase 8's kitchen events through the new publish path.

### Behaviour changes
- P16 PERF-001: invoice number allocated as the last step before the single `SaveChanges` (`Bill.FinalizeWithoutNumber` + `BillWorkflow.AssignPendingInvoiceNumberAsync`); same counter row lock, same upsert, same rollback behaviour, so numbering stays gap-free; audit entries that quote the number are queued with `BillWorkflow.AuditWithInvoiceNumber` (BillFinalized, BillSettled, PaymentReceived: same content and order). `Bill.AssignInvoiceNumber` refuses a second assignment or a non-finalized bill. Slow-query warning (> 100 ms, SQL text only, `QueryTimingInterceptor`), Development-only `Server-Timing` header, `ApiWarmUpService` after start (not in `Testing`). Desktop: virtualized menu grid (`VirtualizingAdaptivePanel`), tile reuse by item reference, `PerfTrace` lines. Android: memoized visible dishes, 60 cards per page with "Show more" (`data-testid="menu-show-more"`), `GetMenuAsync` revalidates with `?version=`.
- P17: `RefreshCoordinator` (250 ms leading delay, single-flight, one trailing run) on Desktop table map and on every Android live page; 60 s safety reload while connected, 15 s while the hub is down (table map, Android Tables/My orders, and Desktop boards marked `ISafetyPolled`); station group joined at connect (RT-008, no all-stations window); `WebRealtimeClient` awaits every `Reconnected` handler (RT-009); orphaned "in progress" idempotency keys created before process start are deleted at start; Android restored pending send checks its key once; Desktop `IRefreshable` on order builder, day end, reports, GST hub.
- P18: sales recognised on the invoice business day (`COALESCE(FinalizedAt, SettledAt)`, status Finalized or Settled); GSTR-1/3B/documents/HSN by invoice date including unpaid invoices; voided invoice counted as cancelled in the month issued; "pending bills" warning lists only Open bills; invoice number month/period and receipt/invoice `BusinessDay` follow the 04:00 cut-off; cancellations report includes takeaway/delivery and counts only the lines this cancellation cancelled; floor performance orders window-limited and group chairs on the primary row (MT3); waiter Orders = distinct orders, AOV net of refunds; day-end bridge (`Reconciliation`) + cash adjustments in day-end and P&L ("Cash shortage (net of excess)"); outstanding report; payments report separates reversals; per-printer queue lanes with circuit breaker (3 failed jobs -> Offline 30 s), `PrintUncertainException` (no auto resend), printer status probe (`DLE EOT`), drawer kick `1B 70 pin 19 FA` after a cash receipt, "No sale" button, persistent failure tracker, per-station KOT printer routing, 5 s double-click guard, KOT non-first copy label "REPRINT - NOT A NEW ORDER" with reason.

## Phases 12, 13, 14, 15 (code-only integration, 2026-12-03; all UNTESTED)
Source notes: `evidence/p12-notes.md`, `p13-notes.md`, `p14-notes.md`, `p15-notes.md`. Merged into `feature/enterprise-restaurant-pos-final` (merges `9c47e80` p12, `c6bcdd4` p13, p14 and p15 merge commits; head 607d745). No test was written or run; the migration was never applied to a database.

### Migration (Phase 12 only)
`Restaurant_Pos/src/HotelPOS.Infrastructure/Persistence/Migrations/20261203090057_Phase48_DeviceSecrets` (commit `6c9472e`). **Not applied to any database.**
| Table | Change |
|---|---|
| `Devices` | `SecretHash` varchar(64) NULL (SHA-256 hex of the device secret) |
| `Devices` | `SecretIssuedAt` timestamp with time zone NULL |
No backfill: existing rows stay NULL = "not enrolled" (they keep signing in by name until their client enrols). `DeviceConfiguration` in `IdentityConfigurations.cs` maps both columns.
Phase 13: no schema. Phase 14: no migration (additive DTO field only). Phase 15: no server change, no migration.
**Seeded data, not a migration (important):** `DbSeeder` runs at every API start. On the first start with this build it (a) adds the eight new permissions (below) as `Permissions`/`RolePermissions` rows: to Admin always (every missing non-`NotForAdmin` permission), and to the default roles that held the old role gate only while no role holds the permission yet; (b) adds setting `Security.DeviceCredentialsEnforced` (Bool, `false`, not public). Because Admin no longer bypasses authorization (SEC-007), an Admin database that has not been through one seeder start has fewer permissions: always let the API start once after restoring a database.

### Permissions (append-only, `Permissions.AddedInPhase12`)
`bills.view`, `print.kot`, `print.invoice`, `kitchen.pickup` (also in `NotForAdmin`: Admin never holds it, as before), `billing.setup.manage`, `billing.discounts.manage`, `menu.stations.manage`, `waiter.workspace`.
| Permission | Replaces | Default holders |
|---|---|---|
| bills.view | GET api/billing/{id} | Admin, Manager, Waiter, Cashier |
| print.kot | KOT document/copies/PDF/amendment | Admin, Manager, Waiter, Kitchen |
| print.invoice | invoice document/copies/PDF | Admin, Manager, Waiter, Cashier |
| kitchen.pickup | kitchen complete/pickup, orders/serve | Manager, Waiter (never Admin) |
| billing.setup.manage | payment methods, taxes | Admin |
| billing.discounts.manage | discount definitions | Admin, Manager |
| menu.stations.manage | preparation stations | Admin |
| waiter.workspace | api/waiter/* | Admin, Manager, Waiter |
Defaults reproduce the old role sets, so the letters in `authorization-matrix.txt` did not change. Other gates now use existing permissions (cashier workspace, receipts/reprints -> `billing.operate`; request-bill -> `orders.create`; kitchen ticket read -> new "any of" policy `kitchen.view | kitchen.pickup`). The Desktop Roles screen got labels for all eight plus `kitchen.handover` and `kitchen.recall`.

### Routes
| Phase | Route | Notes |
|---|---|---|
| 12 new | `GET api/orders/{id}/capabilities` (any signed-in role; a waiter sees only orders they may read) -> `CapabilitiesDto { EntityType, EntityId, Actions[] }` | server-computed action list (state + permission + ownership + lock + claim, not per line item) |
| 12 new | `GET api/bills/{id}/capabilities` (`bills.view`) | same shape; used only by the Desktop bill view (P14) |
| 12 new | `POST api/admin/devices/{id}/reset-secret` (`devices.manage`) | clears the hash, revokes the device's refresh tokens, closes its hub connections; audit `Device.SecretReset` |
| 12 changed | `POST api/auth/approval` now `[Authorize]` (was anonymous); body gains optional `EntityId`, response echoes it | token bound to the requester, the requester's terminal and, when given, the entity |
| 12 changed | `POST api/auth/login` request gains `DeviceId`, `DeviceSecret`, `EnrolDevice`; response gains `DeviceSecret` (shown once). `POST api/devices` request gains `EnrolDevice`; `DeviceDto` gains `HasSecret`, `DeviceSecret` | |
| 12 changed | every `[Authorize(Roles=...)]` in `HotelPOS.Api` replaced by a permission policy | see permissions above; Admin passes by seeded rows only |
`authorization-matrix.txt`: +4 lines appended (per the p12 notes: the two capabilities routes, reset-secret and one more); run `AuthorizationMatrixTests` (re-sort only if the generated order differs). Phases 13, 14, 15: no new API route, no matrix line. Phase 15 adds client route `/menu-admin` (Android/shared app) and newly calls existing routes from Android (`POST api/auth/approval`, `GET/PUT api/menu-items`, `GET api/categories`, `POST api/import/preview|apply|undo`, `GET api/import/last|template|menu-export`, `POST api/orders/{id}/chairs/change`, order/line cancel with `Approval`/`Disposition`).

### Contracts (additive)
- P12: `CapabilityContracts` (`CapabilitiesDto`), `AuthContracts` (`DeviceId`, `DeviceSecret`, `EnrolDevice`), `DeviceContracts` (`HasSecret`, `DeviceSecret`), `SettingsContracts` (`Security.DeviceCredentialsEnforced`), `Permissions`/`RolePermissionMap`, `ErrorCodes` `DEVICE_SECRET_INVALID` (401) and `DEVICE_NOT_ENROLLED` (401) (`DEVICE_DISABLED` stays 403), audit actions `Device.Enrolled` and `Device.SecretReset`, `RealtimeAudience.Permissions` / `ForPermissions(...)`, `HubGroups` perm group. Clients: `ISecureTokenStore` default members (secret in DPAPI on Desktop, Keystore-backed SecureStorage on Android).
- P13: `Contracts/Presentation/StatusState.cs` (`StatusState` 12 values, `StatusStates` mapping); `StatusPresentation` icons PartiallyPaid `clock` -> `pie`, TableStatus.Cleaning `clock` -> `sparkles`. Client-side only otherwise: `Tokens.xaml`, `tokens.css`, `StatusChip` (web + Desktop).
- P14: `MenuEntryDto.RequiresPreparation` (bool, default true; additive, filled by `GetMenu` with one more selected column; older servers omit it so Quick bill lists nothing). No route, no migration.
- P15: none (Android/web client code only).

### Realtime events
No new event. `RealtimeAudience` moved from role names to permissions; the hub joins one `perm:<permission>` group per permission (and still `role:<name>` for UI routing). Audiences: bills `billing.operate` (order watchers `kitchen.view` + `billing.operate`; bill request `billing.operate` + `orders.create`), orders `kitchen.view` + `billing.operate`, tables `tables.operate`, expenses `expenses.view`, devices `devices.manage`, day-end reminder `dayend.run`, printed / print-failed `audit.view`, order-ready/uncollected floor audience `kitchen.pickup` + `kitchen.handover`. Kitchen station routing (`KitchenAudiences`, uncollected reminder) stays role-named. Managers no longer receive device presence events (no `devices.manage`); Admin no longer receives OrderReady (never held pickup).

### Behaviour changes
- P12 SEC-002/007: `AccessEnforcementMiddleware` now runs BEFORE `UseAuthorization` and replaces the token's `perm`/`role` claims per request from `UserAccessCache` (TTL 30 s; dropped at once by `UpdateRolePermissions`, `UpdateUser` role change, `SetUserActive`, password commands); hub groups are re-evaluated for open connections on role-permission or user-role change; no Admin bypass in `PermissionAuthorizationHandler`, `HttpCurrentUser.HasPermission`, `ModuleRegistry.ForUser`, `RolePermissions.ForRolesAsync`, `RoleMapping`, hub kitchen check.
- P12 SEC-006 approval tokens: bound to requester + terminal always, entity only when the caller names one (bill call sites on Desktop). A token for entity A is rejected, without being spent, for entity B; a different requester or terminal is rejected the same way. Old clients sending no `EntityId` still get a requester+terminal token valid for any entity of that action (2 minutes). Wrong approver passwords no longer count towards the approver's LOGIN lockout; they feed an in-memory approval-failure counter (login thresholds) that only pauses approvals for that username (`ACCOUNT_LOCKED` on the approval call); a restart clears it.
- P12 SEC-001 device secret: id + secret identify an enrolled terminal (name ignored); an enrolled terminal logging in by name only is refused (`DEVICE_NOT_ENROLLED`); a terminal without a secret is enrolled only when its client sends `EnrolDevice` (Phase 12 clients always do); a disabled device is refused whatever the name; licence count by device row. Transition mode (`Security.DeviceCredentialsEnforced=false`, default): deviceless login and legacy name-only terminals still work. Enforced mode: login without a terminal refused (loopback administrator excepted); enrolment only while a `devices.manage` user signs in. No mandatory `device_id` claim check in the middleware.
- P12 SEC-008: Android table page and Desktop table details render six order buttons from the order capabilities (local rule is the fallback when the call fails); P14 adds the bill capabilities on the Desktop bill view (Pay, Finalize, Reopen, Void, Reverse, Line discount; a `.approval` entry counts as allowed; fetched once per bill id + row version); P15 adds line Cancel/Change, Withdraw bill, Add supplemental and Mark departed on Android.
- P12 SEC-011/012: Android release builds no longer trust user-installed CAs (debug builds do), cleartext stays (documented LAN exception, docs/ops 02 and 09); CI vulnerability scan covers every project (`scripts/ci/vulnerability-scan.sh`); key and secret rotation runbook `docs/ops/13-key-rotation-runbook.md` (not executed).
- P13: single token vocabulary on both clients; web `StatusBadge` is now a wrapper around `StatusChip` (colours of state-mapped badges change on every screen, intended); nav item accent bar + inset focus ring; reduced motion (CSS media query; Desktop `MotionPolicy`); `ThemeService.Swap` uses a predicate so it never replaces `Tokens.xaml`.
- P14: shell (960x600 minimum with scrolling `MinSizeScrollViewer` below 880x520 DIP, 232/68 sidebar with remembered `SidebarPreference`, foldable groups per user, top bar with breadcrumb/business date/shift chip/overflow menu, single connection chip, merged banner strip, whole-window modals), grid standards (`HorizontalScrollBarVisibility=Auto`, right-aligned numeric columns with numeric `SortMemberPath`), `DataPage` on 20 grid views, `PageHeader.ShowTitle`; Desktop waiter home held orders / local drafts / free tables, Frequent chip (`GET api/waiter/frequent-items`); cashier reversal rows + Reverse (`POST api/billing/{id}/payments/reverse`), line discount (`PUT api/billing/{id}/items/discount`), other-method reconciliation + shift warnings, stacked cashier layout below 1104 DIP, Quick bill; Devices ENROLMENT column + Reset secret, Settings > Security `Security.DeviceCredentialsEnforced`, per-station kitchen printers (`ClientSettings.KotPrinters`) and drawer pin on Printers.
- P15: Android rail from 600 px, master-detail from 720 px, two-pane builder from 1024 px, rem type overlay (`responsive.css`), TextZoom capped at 130 %, pinch zoom on, IME insets, hardware Back closes sheets first, manager approval sheet, Restock/Waste choice on cancel, seat change "Moved", builder chairs across joined tables, `/menu-admin` (limited fields).
Settings: `Security.DeviceCredentialsEnforced` (Bool, default false); client settings `SidebarPreference`, `CollapsedNavGroups` (Desktop `settings.json`).

### Rollback notes
`Phase48_DeviceSecrets` `Down` drops the two `Devices` columns: enrolled secrets are lost and every terminal must enrol again. Rolling the code back past P12 without removing the new `RolePermissions` rows is harmless (extra permissions are ignored). Nothing else in 12-15 is persisted server-side.

## Code-completion wave (code-only, 2026-12-03; all UNTESTED)
Source notes: `evidence/pcg-server-notes.md`, `pcg-secperf-notes.md`, `pcg-desktop-notes.md`, `pcg-android-notes.md`, `pcg-fix-notes.md`. Merged into `feature/enterprise-restaurant-pos-final` (head dd46d8d): server billing/menu/kitchen `6c3d281`, `7529bf5`, `57f8148`, `ef48b8e`, migration `56d5a42`; secperf `fef7381`, `9e660b2`, `e4fbf92`, `d72274e`, `3fa0897`, `7a874de`, `0f967b3` (merge `de0255b`); Android `3cb629a`, `69ceae5`, `3ca8628`, `85e63b5`, `b010bb1` (merge `d244471`); Desktop `f3e68d4`, `29747fc`, `8c01953`, `1d55715`, `8f3b743`, `821c5b0`, `0c676cf`, `024259e` (merge `dd46d8d`); fix `989beff`. No test was written or run and the migration was never applied to a database. All changes are additive; old clients keep working.

### Migration
`Restaurant_Pos/src/HotelPOS.Infrastructure/Persistence/Migrations/20261203100652_Phase49_CodeGaps` (commit `56d5a42`). **Not applied to any database** (do not run `database update` before Phase 21). `has-pending-model-changes` reported no changes after it. It is the only migration of the wave.
| Table | Change |
|---|---|
| `Payments` | `VerificationStatus` int NOT NULL DEFAULT 0 (0 = NotRequired for every existing row); `ExternalTxnId` varchar(100) NULL |
| `BillItems` | `ItemDiscountApprovedBy` int NULL |
| `Categories` | `ParentId` int NULL, self foreign key (Restrict), index `IX_Categories_ParentId` |
| `PreparationStations` | `PickupReminderMinutes` int NULL |
Backfill: none. Every new column is NULL or has the right default for old rows (`ItemDiscountApprovedBy` is not back-filled for old lines; the audit row still names the approver). No new permission, no new setting, no seeder change (secperf reuses existing permissions). The Merge hot spot is `AppDbContextModelSnapshot.cs`: regenerate rather than hand-merge if another migration appears.

### Routes
| Route | Policy | Notes |
|---|---|---|
| `POST api/billing/{id}/payments/{paymentId}/verify` (`VerifyPaymentRequest {Verified, ExternalTxnId, RowVersion}`) -> `BillDetailDto` | `billing.operate` | confirms or rejects a Pending Gateway payment (PAY-003); audit `Payment.Verified`, bill change type `PaymentVerified`; nothing calls it except a person: no gateway, no webhook |
| `GET api/billing/{id}/payment-plan?mode=Equal&parts=3` or `mode=ByAmount&amounts=100,50.5` -> `PaymentPlanDto` | `billing.operate` | read-only shares (equal: extra paise go to the first shares), what remains, whether the plan covers the balance; nothing stored; each share is paid through the normal payment endpoint (BIL-004) |
| `GET api/kitchen/monitoring` -> `KitchenMonitoringDto` | `reports.view` | per station New/Accepted/Preparing/Ready, Delayed, Uncollected, oldest Ready wait, today's completed/handed over/recalled/amendment slips/average prep, plus the uncollected list |
| `GET api/kitchen/orders/{ticketId:int}/amendments` -> `List<KitchenAmendmentDto>` (oldest first) | `PermissionPolicies.KitchenTicketRead` (`kitchen.view` or `kitchen.pickup`) | same policy as `GET {ticketId}`; 404 when the ticket does not exist; matrix line `AMWK-  GET    api/kitchen/orders/{ticketId:int}/amendments` already added |
`authorization-matrix.txt`: three lines for the c-server routes (verify, payment-plan, kitchen/monitoring) plus the amendments line from the fix; no other route in the wave. Run `AuthorizationMatrixTests` (re-sort only if the generated order differs) and refresh any OpenAPI/route-count snapshot.

### Contracts (additive)
- Server billing: new enums `PaymentVerificationStatus` (NotRequired/Pending/Verified/Failed, append-only) and `PaymentPlanMode`. `PaymentDto` + `VerificationStatus`, `ExternalTxnId`, `CanVerify`. `BillItemDto` + `ItemDiscountApprovedBy`. `DayEndSummaryDto` + `Exceptions` (`DayEndExceptionRowDto`: payments, refunds and reversals with no shift id after `Cash.AttributionCutoverUtc`, with the approving manager read from the audit row). `GstIssueCodes.SellerGstinChanged` (`SELLER_GSTIN_CHANGED`).
- Server menu: `Category.ParentId`; `CategoryDto` + `ParentId`, `ParentName`; `CreateCategoryRequest`/`UpdateCategoryRequest` + `ParentId` (update: null keeps, 0 = top level); `MenuCategoryDto` + optional `ParentId`; `MenuItemPortionDto` + `StockUnitsPerPortion`; `SaveMenuItemPortionRequest` + `StockUnitsPerPortion` (null keeps).
- Server kitchen: `KitchenTicketDto` + `CompletedByName`, `CollectedBy`, `RecallCount`, `LastRecallReason`, `Amendments` (list of `KitchenAmendmentDto`) next to `PickupKind` and `AmendmentCount`; Completed lists and ticket detail use the same mapping (`KitchenTickets.ToAmendmentDto`). `StationDto` and `SaveStationRequest` + `PickupReminderMinutes` (null = setting, 0 = off; update: null keeps, negative clears).
- Fix: `AmendItemRequest.Disposition` (`StockDisposition?`: `Restock` or `Waste`, optional; null = by kitchen progress). Validator: `IsInEnum` when present. Applies to kinds Cancel and QtyReduce only (ignored for NoteFix / ModifierFix). Android already sends it as an extra JSON property from a private record in `WaiterApi`; when the field exists nothing changes in the client.
- Secperf: `PosHeaders.DeviceSecret = "X-Device-Secret"` (hub handshake only); LoadTest JSON `StepResult` + optional `ServerP95`, `DbP95`; `ISettingSnapshot` (Application, implemented by `AppDbContext`). No route, no DTO change.
- Import/export: the menu export CSV has two extra trailing columns, `Parent category` and `Image file` (file name only); the importer does not read them back and does not import subcategories or images.
- Client-only: Android route guard and shell mode (`ShellModes.ForRoute`, `ShellModes.MayOpen`), `BackLayer`, `IMenuCacheStore` and `IFileHost.PickImageAsync` (default members), `SafetyPoller` (`Client.Shared/Services`), `KitchenRules.PickupText/AmendmentText`, new Android calls `KitchenApi.RecallAsync(..., approval)`, `RequestApprovalTokenAsync` (`POST api/auth/approval`, action `void`), amendments read, `GET api/bills/{id}/capabilities` (`bill.print`), menu admin calls `GET api/taxes|stations|modifier-groups`. Desktop: `IKitchenApi.GetAmendmentsAsync` (a 404 is tolerated), `Modules/Reports/Outstanding*` (new screen over the existing `GET api/reports/outstanding`), `Tokens.HighContrast.xaml` and `ThemeService` support, `EditorDrawer.Enabled`; `ShiftBarView` and `DeviceStatusCard` deleted (unused).

### Realtime events
No new event name. `KitchenTicketUpdated` now also reaches holders of `billing.operate` (`KitchenAudiences.Monitoring`; order events already did). Menu import apply/undo also publish `StockChanged` for the dishes whose count or switch they touched, next to `MenuChanged`. The hub verifies `X-Device-Secret` when present for an enrolled device (mismatch aborts the connection); a missing header is still accepted because the Android client does not send it yet.

### Permission and security changes (secperf; no new permission, no schema)
- SEC-003: every handler-internal `IsInRole(Roles.X)` in `HotelPOS.Application` is gone except `UserAdministration` line 28 (only an Admin may touch an Admin account: a role identity rule, kept on purpose). Shared rules live in `Features/Security/StaffScope.cs`. Mapping (default seeds give the old answer): waiter-only (`OrderSteps`/`BillSteps`) = `orders.create` and not `orders.edit.any` and not `billing.operate`; manager overrides (`ManagerApprovals.IsManager`: bill claim override, combine, release, withdraw) = `billing.void`; `PrintDocuments.IsDesk`, `BillLetterHelper.IsPrivilegedViewer` = `billing.operate`; `CompletePrint`, `PrintLog`, `GetPrintFailures` = `audit.view`; `PickupPolicy` = `kitchen.pickup` and (`orders.edit.any` or owner); `RecallKitchenTicket` approval exemption = `ApprovalRules.CallerMayAct(Void)` (= `billing.void`); `includeInactive` guards = `menu.manage` (items, categories, modifier groups) and `tables.manage` (table map, sections); `GetMyTables` role terms dropped.
- `ApprovalRules.MayApproveAsync`: Admin shortcut removed (Admin's permission rows decide, as SEC-007 intends); an action with no own permission (discount above the cashier limit) needs `billing.discounts.manage` (Manager, Admin).
- Desktop view-model role checks now read permissions: `DashboardViewModel` (`reports.view`, `devices.manage`, `audit.view`), `ShiftBarViewModel` (`shift.operate`), `ExpensesViewModel` (`expenses.view`/`expenses.manage`), `BillDetailViewModel._isManager` (`billing.void`), `CashierWorkspaceViewModel.Destinations` (`CanTakePayment` = `billing.operate`, `CanOpenShift` = `shift.operate`).
- SEC-001 mandatory device claim: `AccessEnforcementMiddleware` refuses (401 `DEVICE_NOT_ENROLLED`) any API or `/hubs` request whose token has no `device_id` claim while `Security.DeviceCredentialsEnforced` is true; exempt: `/api/auth/**`, `/api/system/info`, and a `devices.manage` holder from loopback. The default stays `false`: nothing changes until the owner flips it.
- SEC-001 enrolment race: `DeviceCredentials.TryEnrolAsync` claims the secret with one conditional `UPDATE ... WHERE SecretHash IS NULL`; the loser gets `DEVICE_SECRET_INVALID` (audit reason `DeviceEnrolRace`), on sign-in (`DeviceLoginGate`) and on `POST api/devices` (`RegisterDevice`). It needs a real relational provider (`ExecuteUpdateAsync`).
- Desktop `RealtimeClient` sends `X-Device-Secret` (DPAPI store; optional constructor argument). SEC-012: `.github/dependabot.yml` (NuGet under `Restaurant_Pos`, GitHub Actions; weekly; grouped; PRs only).

### Behaviour changes
- PAY-003: a payment on a `Gateway` method is recorded Pending with `Status = Voided` and `VerificationStatus = Pending`, so every "all payments except Voided" total skips it; it does not count in `PaidAmount`, shifts or reports until verified. Rejecting it, settling, voiding or reopening the bill fails the other pending rows. Verification changes no shift or day: the row keeps the shift and time it was recorded with.
- GSTR-1: `Bill.SellerSnapshotJson` decides intra/inter-state and the default place of supply per invoice; the return header GSTIN stays the live setting; `SELLER_GSTIN_CHANGED` when the two differ. Day-end and P&L reading `CashAdjustments` was already done in Phase 18 (RPT-008).
- Combine (BIL-012): every live bill of the chosen orders comes along (all Open, unpaid, not held by another counter, from at least two different orders); a split is undone and one bill covers the merged order. The command is one transaction (inner commands join it), so a later failure rolls everything back; the error hints now say "Nothing was changed."
- Menu: `GetStockOverview` also lists active dishes switched off without a count. Weight-based portion stock (BD-19): `OrderStock` takes and returns `ceil(sum(quantity x units))` per dish per request (`QuantitiesAsync`). Import apply/undo publish `StockChanged`.
- Kitchen: `NotifyUncollectedTickets` applies the per-station `PickupReminderMinutes` per ticket. Amend (fix): Cancel / QtyReduce on a not-started line (New/Accepted) restocks (null or Restock) or, with Waste, writes off through new `OrderStock.WritePartOffAsync` (ledger `OrderRelease` + `Waste`, count unchanged, slip `WasteRecorded = true`); on a started line (Preparing/Ready) null and Restock write off as before with no stock movement (cooked food is never put back), an explicit Waste adds the ledger rows. Exactly one of restore or write-off runs; the slip waste flag = started OR Waste chosen. Approval and reason rules are unchanged.
- Perf (PERF-005): `ISettingSnapshot` reads the whole Settings table once per context (request or background iteration) and drops it when that context saves a `Setting`; `SettingReader.SettingAsync` uses it. `GetMyTables` loads orders without items and sums the unbilled amount in SQL for the waiter's own orders. `GetTableMap` no longer multiplies rows by chair count (merged tables loaded by a second query; both queries are tracked). Same data returned. LoadTest prints `ServerP95` and `DbP95` from the `Server-Timing` header. PERF-001 path untouched.
- Realtime/Desktop: order builder with a restored draft whose key is unconfirmed asks `GetByKey` once (found = pending cleared, draft deleted, cart cleared, toast, navigate; never auto-billing); Kitchen Stock page is `ISafetyPolled` (15 s hub down, 60 s up); KDS timer reloads every 15 s while the hub is not connected. Cashier workspace gets a kitchen-event strip and live refresh. Android: Table details and Order builder poll every 15 s only while not Connected; `SafetyPoller` is available for other pages.
- Android: persistent menu cache (`IMenuCacheStore`, a file keyed by server address) used only to supply the `?version=` for revalidation, never to show the menu offline; menu admin gains create, remove (server deactivation), tax, station, portions, option groups and picture; recall approval sheet; amend Restock/Waste choice for not-started lines; semantic state colours and `StatusChip` on chair nodes and floor tiles; shell follows the route with a route guard; IME inset on API 35+ only.
- Desktop: reduced motion for progress bar and BusyOverlay, high-contrast tokens, StatusChip on table tiles, legend and device pill, Refunds and Shift tabs in the cashier workspace, overlay editor drawer below 1200 DIP, DataPage on audit log / day-end history / shifts / print log, PageHeader on Sections, Categories, Taxes, Stations, Devices, Backup, Roles, day-end exceptions / adjustments / bridge cards, Outstanding screen, force-close other-method boxes, tolerant decimal parsing, reversal rows skip the receipt banner, pickup kind and amendment history in Completed list, waiter home in-the-kitchen list and pickup history.
Settings: none new.

### Rollback notes
`Phase49_CodeGaps` `Down` drops the five columns, the `Categories.ParentId` index and foreign key: Pending payment rows would lose their status (a Pending Gateway payment is stored as `Voided`, so it would read as a plain voided payment), subcategory links and per-station reminder values are lost. Rolling the code back without the migration is harmless for the columns (extra columns are ignored); rolling the code back past the secperf permission mapping needs no data change.
