# 32 Implementation State

| Field | Value |
|---|---|
| Branch | `feature/enterprise-restaurant-pos-final` (from `main` 6e770eb; not pushed) |
| Last verified checkpoint | Phase 0–2 complete (audit + plans), 2026-12-02 |
| Next action | Execute `plans/P02B_P0_CONTAINMENT.md` Task 6 (owner: one task at a time, confirm before the next) |
| Code changes so far | 2B-T1 payment filters; T2 settle keeps live tickets; T3 OrderBatchKeys; T4 merge moves tickets; T5 `TableDto.HasSeveralGroups` + Android/desktop no default order on multi-group tables, desktop group list |
| Migrations added | Phase37_OrderBatchKeys (OrderBatchKeys table + backfill from Orders.LastAppendKey; KitchenOrders.MergedFromOrderId) — next: Phase38_KitchenPickupKind |
| Last full test run | 1917 passed / 0 failed / 2 skipped @ 6e770eb (`evidence/phase0-test-summary.txt`) |
| Blockers | none for 2B–6. Hardware gates (devices, thermal printer, clean VM, multi-terminal Wi-Fi) remain NOT VERIFIED. |
| Owner questions pending | BD-10/11/15 (CA confirmation), BD-17 (Android cashier scope), installer/APK builds (Phase 21), JWT key rotation (SEC-010) |

## Log
- 2026-12-02 — Phase 0 baseline (build + tests green). Phase 1 audits by 5 parallel read-only reviewers; planner
  re-verified each P0 in source. Wrote 00, 03, 04, 30, 31, 32, 38, 39 and plans 2B/3/4/5/6.
- 2026-12-02 — 2B Task 1 done. Ruling: plan's `PaymentCounting.CountsTowardMoney` helper dropped (EF cannot translate a
  static method in a LINQ filter); filters use `Status != Voided` inline with comments — cost if wrong: none (same
  behaviour). Execution mode: owner asked to finish one task and ask before continuing, so no continuous run.
- 2026-12-02 — 2B Task 2 done. Rulings: (1) closing a Paid order moved into `KitchenSync.Recompute` via an optional
  `closeSettledOrder` flag (callers: KitchenTickets.ChangeCoreAsync, ServeOrder) instead of a new method — keeps the
  returned KitchenChange accurate for events; cost if wrong: another ticket-finishing path (e.g. a future handover
  command in Phase 8) must pass the flag. (2) Two existing tests encoded the bug (pay with uncooked food, expect
  order Completed / no pending tickets): `BillingTests.Refund_WithApproval_*` and `ReportTests.Dashboard_*` now cook
  and serve first; assertions unchanged. (3) Known follow-up: a Paid dine-in order with a live ticket still frees its
  chairs/table at payment — Phase 4 (PaidSeated) changes that.
- 2026-12-02 — 2B Task 3 done. Rulings: (1) key reused on a *different* order answers `DUPLICATE` (409) — the plan only
  said "conflict"; cost if wrong: a client that wrongly reuses a key sees an error instead of a silent replay.
  (2) `OrderBatchKey` is not a `BaseEntity` (key is the PK, no audit columns) and rows are never purged — one 40-byte row
  per append. (3) `KitchenOrders.MergedFromOrderId` added in this migration with the property but unused until Task 4.
  (4) Backfill SQL ran against empty tables in the test DB (syntax verified); not exercised with data — verify on a
  copy of a real DB in Phase 21 migration verification. (5) Lookup-by-key endpoint (`GET api/orders/by-key/{key}`) is
  built in Task 6 on top of OrderBatchKeys.
- 2026-12-02 — 2B Task 4 done. Rulings: (1) each source batch is shifted after the target's batches
  (offset = target.CurrentBatch) for both items and tickets, so grouping survives; the plan only said "keep batch".
  Ticket numbers (printed identity) are unchanged; `MergedFromOrderId` records the origin. (2) Cancelled source
  tickets stay with the cancelled source order; every other ticket (incl. Completed) moves. (3) Draft source or target
  → `ORDER_LOCKED` (refuse, not auto-submit). (4) `MergeOrders` still skips ownership/edit-lock/row-version checks
  (FLR-008) and has no preview (FLR-007) — Phases 4/5. (5) Only the API controller calls merge; no client UI does.
- 2026-12-02 — 2B Task 5 done. Rulings: (1) no new `ActiveOrders` DTO and no new server query: `TableDto.BillLetters`
  (already privacy-masked, covered by `TableBillLetterChairSeatingTests`) is the group list; `ActiveGroupCount` /
  `HasSeveralGroups` are computed on `TableDto` (serialised read-only like `AvailableBillLetters`). (2) `Table.CurrentOrderId`
  is NOT nulled for multi-group tables: Release/New-order buttons are keyed on it being null and would appear on a table
  with seated groups. (3) Android: no new group list — the existing ChairPicker is the chooser (own group opens
  `orders/{id}`); tables picker sheet routes multi-group tables to `tables/{id}`. (4) Desktop: group list in
  TableDetailsView, tile keeps BillLetters from the last map load only (realtime status events carry none).
  (5) Application-level `GetTable` test from the plan dropped (already covered by API tests above).
