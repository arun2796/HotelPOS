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
