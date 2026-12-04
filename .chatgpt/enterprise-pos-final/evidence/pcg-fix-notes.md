# pcg-fix notes (branch feature/c-fix, server only, code-only: no tests written or run)

## Added
1. `AmendItemRequest.Disposition` (`StockDisposition?`, optional, additive) in Contracts/Kitchen/KitchenContracts.cs.
   - Validator: `IsInEnum` when present (AmendItemRequestValidator).
   - Handler (AmendOrderItem.cs) applies it to the removed quantity of `Cancel` and `QtyReduce`; ignored for NoteFix / ModifierFix.
   - New `OrderStock.WritePartOffAsync(item, quantity, reason, orderId)`: ledger rows OrderRelease + Waste (count unchanged, portion-aware via
     the same QuantitiesAsync as RestorePartAsync). Saved in the order's own transaction.
2. `GET api/kitchen/orders/{ticketId:int}/amendments` -> `List<KitchenAmendmentDto>` (oldest first).
   - `GetKitchenTicketAmendmentsQuery` + handler (Application/Features/Kitchen/Queries/GetKitchenTicketAmendments.cs),
     `KitchenTickets.GetAmendmentsAsync` (404 when the ticket does not exist).
   - Mapping reused: extracted `KitchenTickets.ToAmendmentDto` (same projection the ticket DTO `Amendments` already used; ticket DTO output unchanged).
   - Policy: `PermissionPolicies.KitchenTicketRead` (kitchen.view or kitchen.pickup), same as `GET {ticketId}`, because the amendments are
     part of that ticket's DTO. Matrix line added: `AMWK-  GET    api/kitchen/orders/{ticketId:int}/amendments`.

## Rulings (stock, no double movement)
| Kind | Ticket | Disposition null | Restock | Waste |
|---|---|---|---|---|
| Cancel / QtyReduce | New / Accepted (not started) | removed qty returned to stock (unchanged) | same as null | written off: ledger OrderRelease + Waste, count unchanged, slip `WasteRecorded = true` |
| Cancel / QtyReduce | Preparing / Ready (started) | written off as before: no stock movement (unchanged), `WasteRecorded = true` | same as null: cooked food is never put back (same rule as the cancel path) | written off, plus ledger OrderRelease + Waste rows (count unchanged) |
- Exactly one of restore / write-off runs per amend, never both; slip `waste` flag = started OR Waste chosen.
- Started + null keeps the old behaviour (no ledger rows); only an explicit Waste adds ledger rows. CancelOrderItem records PreparedCancelled for
  started lines; the amend path was left as is (out of scope).
- Approval / reason rules unchanged: choosing Waste on an unstarted dish does not by itself require a manager.

## Tests expected to break / to add (not touched)
- AuthorizationMatrixTests: snapshot already updated here with the new GET line.
- Any route-count / OpenAPI snapshot may need a refresh.
- Existing amend tests should not change (null = old behaviour). Suggested new: amend Waste on unstarted Cancel and QtyReduce (count unchanged,
  Waste ledger row), Restock on started (no restore), GET amendments (200 ordered, 404 unknown ticket, waiter allowed).

## API change lines for doc 28
- `POST api/orders/{id}/items/{itemId}/amend` body gains optional `disposition` (`Restock` | `Waste`; null = by kitchen progress); Cancel / QtyReduce only.
- NEW `GET api/kitchen/orders/{ticketId}/amendments` -> `ApiResponse<List<KitchenAmendmentDto>>`; policy kitchen.view or kitchen.pickup (matrix `AMWK-`); 404 if ticket unknown.
