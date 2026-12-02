# 18 — Stock, sold-out, portions, ledger, and Excel menu import/export

Read-only source audit, 2026-12-02, branch `feature/enterprise-restaurant-pos-final` (HEAD 6e770eb). Paths are relative to
`Restaurant_Pos/src/` unless they start with `tests/` or `docs/`. Nothing was built or run. Owner decisions still open:
DEC-1 (1 portion = 1 count, no unit conversion) and DEC-2 (turning tracking off does not reopen a sold-out dish), from
`.chatgpt/desktop-android-transformation/06_MASTER_ISSUE_REGISTER.md:23-24`.

---

## 1. Current implementation

### 1.1 Model
- `MenuItem` (`HotelPOS.Domain/Menu/MenuItem.cs`): `IsAvailable` (`:39`); `StockMode` None/Exact/Approximate, `StockOpening`,
  `StockRemaining int?` (`:161-163`); `IsStockTracked` (`:168`); `ReorderLevel` (`:171`); `PackagingCharge` (`:166`);
  `RowVersion` (`IHasRowVersion`, `:9`). One stock count per **MenuItem**. Portions have no count of their own.
- `MenuItemPortion` (`MenuItemPortion.cs:21-31`): Name, Price, IsDefault, IsActive, SortOrder. `Quantity`/`Unit` are labels
  only and never change stock or price (`:25-27`). `MenuItem.Price` mirrors the default portion (`MenuItem.cs:53, 147`).
- Ledger `StockMovement` (`StockMovement.cs:9-33`): MenuItemId, Type (Opening, Refill, OrderReservation, OrderRelease,
  Waste, Adjustment; `HotelPOS.Contracts/Enums/StockMovementType.cs`), Previous/Changed/New, OrderId, Remarks, plus the
  CreatedBy/At audit stamp.
- Domain helpers `MenuItem.TryConsumeStock/RestoreStock` (`MenuItem.cs:237-273`) are **not used**. The real logic is SQL
  in `OrderStock`.

### 1.2 Where stock moves
| Event | Code | Effect |
|---|---|---|
| Cart add, draft save, held order | `CreateOrder.cs:201-208` (only when `Submit`), `ReplaceOrderItems.cs` | none ✔ |
| Commit for preparation (create+submit, submit held, append) | `Features/Orders/OrderStock.cs:40-101`, called from `CreateOrder.cs:203`, `SubmitOrder.cs:109`, `AppendOrderItems.cs:110` | Exact: `UPDATE … WHERE StockRemaining >= qty` (`:68-73`). Approximate: clamp at 0 (`:74-78`). `IsAvailable = remaining > 0`. Writes an `OrderReservation` row (`:79-85`). Refusal message "Only {n} {Name} left, but {q} were ordered…" (`:88-92`) rolls the whole command back (`TransactionBehavior.cs:44-48`) |
| Kitchen accept/start/ready, reprint, bill preview, payment, transfer, move | no call into `OrderStock` (grep: only Orders and Billing void/refund use it) | none ✔ |
| Merge | `MergeOrders.cs` | none directly, but see STK-003 |
| Cancel item | `CancelOrderItem.cs:125` → `RestoreAsync` | puts back the full qty, ticket New/Accepted/**Preparing** |
| Cancel order | `CancelOrder.cs:122` → `RestoreAsync` on all `Sent` lines | puts back everything, status up to **Ready** |
| Void bill / refund | `VoidBill.cs:128`, `RefundPayment.cs:131` → `DisposeAsync` (`OrderStock.cs:132-186`) | per line: choice Restock or Waste, else default by "started" |
| Refill / opening | `Features/Menu/Commands/SetMenuItemStock.cs:59-82` | tracked entity plus RowVersion. Ledger row Opening/Refill |
| Waste / correction | `AdjustMenuItemStock.cs:67-81` | conditional UPDATE, no negative counts. Ledger row |
| Sold-out toggle | `SetMenuItemAvailability.cs:41-54` | audit only. Refuses "available" for a tracked item at 0 |
| Excel import | `Features/Import/ImportExecutor.cs:212-226, 237-247, 257-269` | `ConfigureStock` resets Opening and Remaining. Ledger row Opening (import) |
| Import undo | `ImportExecutor.cs:337-340, 429` | **deletes** the ledger rows and restores the snapshot count |

### 1.3 Visibility
Every reservation or release calls `PublishMenuChangeAsync` (`OrderStock.cs:210-219`), which sends `MenuChanged` to all
clients. They reload the menu: Android `OrderBuilderPage.razor:478`; desktop tile `OrderBuilderViewModel.cs:51-57`;
kitchen `Pages/Kitchen/StockPage.razor:178-184`; card `Shared/MenuItemCard.razor:80`. Every device shows the server count.

### 1.4 Order-line snapshot
`OrderItemFactory.cs:137-159`: name (with Parcel), unit price = portion price + packaging, `TaxId` and `TaxRatePercent`,
station, modifier name and delta, portion id, name, qty and unit. The portion is resolved on the server and never trusted
from the client (`:128-133`). An unavailable item is refused when the line is built (`:82-85`).

---

## 2. Requirement coverage
| # | Requirement | Status | Evidence |
|---|---|---|---|
| 5.1 | Modes exact / approximate / none | Implemented | `StockTrackingMode`; `OrderStock.cs:62-78` |
| 5.2 | Sold out | Implemented, but merged with stock zero | `IsAvailable` is a single flag (STK-004) |
| 5.3 | Refill | Implemented | `MenuItem.AddStock` `:218-233`; Refill ledger row |
| 5.4 | Correction | Implemented | `AdjustMenuItemStock` |
| 5.5 | Availability toggle | Implemented | `SetMenuItemAvailability` |
| 5.6 | Audit history | Partial | Ledger plus `GetStockHistory`/`GetStockMovements`. Tracking-off has no row (STK-008); import undo deletes rows (STK-005) |
| 5.7 | All devices show the server qty | Implemented | §1.3 |
| 5.8 | Deduct once at commit-for-preparation | Implemented, except merge+submit (STK-003) | `StockRulesTests:69,88` |
| 5.9 | Not on cart add, reprint, accept, bill preview, payment, merge or transfer | Implemented, with STK-003 as the exception | §1.2 |
| 5.10 | Concurrent last portion → transactional, never negative for Exact | Implemented | conditional UPDATE, row lock. `StockRaceApiTests:28` (14 captains, 9 portions) |
| 5.11 | Message "Only N portions available", cart kept | Implemented (wording differs). Cart kept on Android (`OrderBuilderPage.razor:873-879` does not clear) and desktop (`SaveLocalDraft`) | `OrderStock.cs:92` |
| 5.12 | Unprepared cancel → restock; prepared → not restocked | **Wrong** | STK-001, STK-002 |
| 5.13 | Wasted / returned / refund-without-return | Partial | Only void and refund offer `StockDisposition` (`OrderStock.cs:132-151`). Item and order cancel do not |
| 5.14 | Never auto-restock consumed or wasted food | **Wrong** | STK-001/002 |
| 5.15 | Portions independently priced | Implemented | `MenuItemPortion.Price`; factory `:143` |
| 5.16 | Default 1 count per portion | Implemented | `OrderStock.Quantities` `:221-224` (by MenuItemId, sum of Quantity) |
| 5.17 | Optional measured-unit tracking per item | Missing (DEC-1) | design §4 |
| 5.18 | Existing stock data not reinterpreted | Implemented today. Any DEC-1 change must default the weight to 1 | §4 |
| 5.19 | Menu changes do not alter committed lines | Implemented | `OrderItem.cs:7-8`; factory snapshot |
| 6.1 | Template: portion columns | Implemented | `ImportTemplates.cs:15`, `ImportPlanning.cs:65-70` |
| 6.2 | Template: image | Missing | no column; image only through `UploadMenuItemImage` |
| 6.3 | Template: category / subcategory | Partial: category only | no parent on `Category` (domain has no `ParentId`) |
| 6.4 | Template: price, tax, packaging, stock | Implemented, but the tax help is wrong (STK-006) | `ImportTemplates.cs:76,79,84-86` |
| 6.5 | Export menu to the same template | Missing | no menu export endpoint or query (only `ReportTables`, `ExportReport`) |
| 6.6 | Docs match the template | **Wrong** | STK-010 |

---

## 3. Issues

### STK-001 — Cancelling an order restores stock for food already cooked or served — **P1**
- **Evidence:** `Features/Orders/Commands/CancelOrder.cs:122` calls `RestoreAsync(order.Items.Where(i => i.Status == Sent))`
  for every Sent line. `OrderStateMachine.CanCancel` allows Preparing and Ready (`OrderStateMachine.cs:48-49`). The
  ticket status is ignored. Batches already served (ticket Completed) while a later batch is Preparing are restored too.
- **Reproduction:** order #101 is Ready (Biryani×3, Exact 10 → 7). The manager cancels with a reason. Stock goes back to
  10 and three phantom portions can be sold.
- **Root cause:** release is keyed on line status, not on kitchen progress.
- **Proposed fix:** add `CancelOrderRequest.Disposition: StockDisposition?`. In the handler, build
  `(item, started)` from the tickets (Started = ticket status ≥ Preparing, or Completed) and call the existing
  `_stock.DisposeAsync(lines, request.Disposition, reason, order.Id)` instead of `RestoreAsync`. With no choice, unstarted
  lines are restocked and started lines are written off (Waste row). Same contract as void.
- **Verification:** `tests/HotelPOS.Application.Tests/Orders/StockRulesTests.cs`,
  `CancellingAReadyOrder_WritesOffStartedDishes_AndRestocksOnlyUnstarted`.

### STK-002 — Cancelling an item restores stock even when its ticket is Preparing — **P1**
- **Evidence:** `CancelOrderItem.cs:98-116` allows Preparing (manager or approval), then `:125` runs `RestoreAsync`
  unconditionally.
- **Reproduction:** Dosa×2 Preparing. The manager cancels and stock goes up by 2, though the batter is already on the tawa.
- **Proposed fix:** `CancelOrderItemRequest.Disposition: StockDisposition?`. For `ticket.Status == Preparing`, default to
  Waste via `DisposeAsync([(item, started: true)], …)`. For New/Accepted, restock.
- **Verification:** `StockRulesTests.CancellingAPreparingLine_DefaultsToWaste_LedgerShowsReleaseAndWaste`.

### STK-003 — Merge into a held draft and then submit deducts the moved dishes twice (and sends them to the kitchen again) — **P1**
- **Evidence and fix:** see ORD-004 in `11_ADDITIONAL_ORDER_WORKFLOW.md` (`MergeOrders.cs:83-98`, `Order.cs:137-141`,
  `SubmitOrder.cs:109`).
- **Verification:** `StockRulesTests.MergeThenSubmit_DoesNotReserveTwice` (expect a refusal after the fix).

### STK-004 — Sold-out switch and stock count are one flag: waste, correction or reload turns a manually switched-off dish back on — **P2** (related to DEC-2)
- **Evidence:** `AdjustMenuItemStock.cs:73` sets `IsAvailable = StockRemaining + delta > 0` (a waste of 1 on a dish
  switched off with 10 left switches it back on). `MenuItem.ConfigureStock` sets `IsAvailable = qty > 0` (`:206`).
  `AddStock` sets `IsAvailable = true` (`:232`). The `OrderStock.ReserveAsync` Approximate path sets `IsAvailable` from the
  count (`:78`). `RestoreAsync` uses `IsAvailable || StockRemaining == 0` (`:113`).
- **Reproduction:** the kitchen marks Biryani "sold out" (gas problem) with 10 left. The supervisor logs waste of 1. Biryani
  reappears on every captain's menu.
- **Root cause:** there is no separate "manual off" state.
- **Proposed fix:** new column `MenuItems.ManuallyUnavailable bool NOT NULL DEFAULT false`. `SetAvailability(false)` sets
  it. The effective availability `IsAvailable` = `!ManuallyUnavailable && (!IsStockTracked || StockRemaining > 0)`.
  Keep `IsAvailable` as the stored projection that the SQL updates write as
  `!m.ManuallyUnavailable && m.StockRemaining - q > 0`. Migration: `ManuallyUnavailable = NOT IsAvailable AND
  (StockMode = 0 OR StockRemaining > 0)`.
- **Verification:** `StockRulesTests.WasteOnAManuallySoldOutDish_KeepsItOff`.

### STK-005 — Import undo deletes ledger rows and overwrites the live count with the pre-import snapshot — **P2**
- **Evidence:** `ImportExecutor.cs:337-340` (`_db.StockMovements.Remove`). `:429`
  (`RestoreStockState(b.StockMode, b.StockOpening, b.StockRemaining, b.IsAvailable)`).
  `UndoImportCommand` is allowed for the latest batch with no age limit (`ImportRequests.cs:227-307`).
- **Reproduction:** import sets Idli Exact 200. 30 are ordered (ledger −30, count 170). Undo: the count returns to the
  old value (e.g. 0 or 50), the Opening(import) row is deleted, and the 30 reservation rows no longer reconcile.
  `StockMovement` says "a count is never changed without a row" (`StockMovement.cs:7-8`), and that is broken here.
- **Proposed fix:** on undo, do not delete movements. Write a compensating `Adjustment` row (remarks "Import #{id} undone")
  for `snapshotRemaining - currentRemaining`, or refuse to undo the stock part when any `OrderReservation` exists after
  `batch.AppliedAt`.
- **Verification:** `tests/HotelPOS.Application.Tests/Import/ImportTests.cs`,
  `Undo_AfterOrders_KeepsLedgerAndCountConsistent`.

### STK-006 — Template says "Tax blank uses the default", but there is no default: the item is taxed at 0% — **P1** (money)
- **Evidence:** help text at `HotelPOS.Infrastructure/Documents/ImportTemplates.cs:76`. The importer resolves the tax only
  from the row (`ImportExecutor.cs:190-192`) and creates with `tax?.Id` = null (`:232`). The order line takes
  `menuItem.Tax?.RatePercent ?? 0m` (`OrderItemFactory.cs:146-147`). No default-tax setting exists anywhere (grep
  `DefaultTax`: no hits).
- **Reproduction:** the owner imports 80 dishes with the Tax column blank, believing the template. Every bill charges 0%
  GST.
- **Proposed fix:** either (a) a setting `SettingKeys.DefaultTaxId`, applied in `ImportExecutor` for new items when the
  tax is blank, plus a planning warning "n items have no tax"; or (b) correct the help text to "Blank = no tax" and add a
  Step-3 warning. (a) is backward compatible because the setting is unset by default.
- **Verification:** `ImportTests.BlankTax_UsesDefaultTaxSetting_OrWarns`.

### STK-007 — Re-importing a price list with stock columns resets live counts mid-service — **P2**
- **Evidence:** `ImportExecutor.cs:212-219` calls `ConfigureStock(mode, count)` on existing items, which sets Opening and
  Remaining to the sheet value (`MenuItem.cs:203-206`). The template sample rows have Stock count filled
  (`ImportTemplates.cs:30-34`). The help says "opening / available count" (`:85`).
- **Reproduction:** at 13:00 the owner re-imports to change prices from an earlier export of the sheet. Idli goes back to
  200 though 140 were sold.
- **Proposed fix:** in planning, flag existing tracked items whose sheet count differs from the live count. Require an
  explicit "Reset stock counts" checkbox in Step 3 (`ImportMenuRequest.ResetStock bool`, default false). When it is false,
  ignore `stockCount` for existing items.
- **Verification:** `ImportTests.Reimport_WithoutResetFlag_KeepsLiveCount`.

### STK-008 — Turning tracking off writes no ledger row — **P3**
- **Evidence:** `SetMenuItemStock.cs:77` (a ledger row only when `Mode != None`). `MenuItem.ConfigureStock(None)` nulls
  the count (`:190-195`).
- **Proposed fix:** write `Adjustment` with `Changed = -previous`, remarks "Tracking turned off".
- **Verification:** `StockRulesTests.TurningTrackingOff_LeavesALedgerRow`.

### STK-009 — Reservation order is not deterministic (deadlock), the Approximate ledger uses a stale read, only the first shortage is reported — **P3**
- **Evidence:** `OrderStock.cs:49` iterates in cart order. Two carts {X,Y} and {Y,X} at once can deadlock in PostgreSQL
  (40P01 → 500 → client retry). UNCONFIRMED in practice, but the code allows it. `:51,83` computes `taken` from the
  pre-UPDATE `AsNoTracking` read, so the Approximate ledger Previous/Changed can misstate under concurrency. `:88-92`
  returns on the first short item.
- **Proposed fix:** `foreach (var (id, q) in wanted.OrderBy(k => k.Key))`. Use
  `UPDATE … RETURNING "StockRemaining"` (raw SQL) to get before and after atomically. Collect all shortages into one
  `AppErrors.BusinessRule` with a per-item list (`errors[]`).
- **Verification:** `tests/HotelPOS.Api.Tests/StockRaceApiTests.cs`, `OppositeCartOrder_NoDeadlock`.

### STK-010 — Docs contradict the code and the template — **P3**
- `docs/07-menus-screens-and-fields.md:595` lists 9 menu import fields. The code accepts 20 (`ImportPlanning.cs:63-82`):
  Portion, Portion qty, Portion unit, Default portion, Portion active, Packing charge, Sort order, Available, Stock
  tracking, Stock count and Low stock at are missing from the doc.
- `docs/07-menus-screens-and-fields.md:64` says "Low stock still has no data behind it". `MenuItem.ReorderLevel`
  (`:171`), `SetReorderLevel` and the import column "Low stock at" exist.
- `docs/ops/12-portions-release.md:17,65` says "a portions column in the Excel menu import" is not included, but it is
  (`ImportTemplates.cs:15`).
- The template sample "Chicken Biryani Half 500 GM / Full 1 KG, Exact 40" (`ImportTemplates.cs:31-32`) suggests weight,
  but each portion takes 1 count (`OrderStock.cs:221-224`). The help sheet never says so. Add the line "Stock count is in
  portions sold: a Half and a Full each take 1".
- **Fix:** update the docs and the help sheet. **Verification:** `ImportTests.TemplateHeaders_MatchImportFields` (assert
  headers == `ImportFields` labels).

### STK-011 — Equal-split share lines carry a real MenuItemId and are Sent, so a later cancel restocks phantom units — **P3**
- **Evidence:** `SplitOrder.cs:192-217` creates `new OrderItem(template.MenuItemId, "Equal Share…", …, 1, …)`. It is
  Sent through `Order.ReplaceActiveItemsWithSingleLine` (`Order.cs:166`) or `AbsorbItem`. Then
  `CancelOrder.cs:122` → `RestoreAsync` puts back 1 unit per share.
- **Proposed fix:** add `OrderItem.IsShareLine bool` (or a `MenuItemId` sentinel). Exclude it in `OrderStock.Quantities`.
- **Verification:** `StockRulesTests.CancellingASplitShare_DoesNotRestock`.

### STK-012 — Menu export and template round-trip are missing; no image or subcategory columns — **P3** (feature gap)
- **Evidence:** no export query or endpoint for the menu (only `Features/Exports/ReportTables.cs`,
  `Queries/ExportReport.cs`). `Category` has no parent. Images only through `UploadMenuItemImage`.
- **Proposed fix:** `ExportMenuQuery : IQuery<ExportFile>` writing exactly the `ImportTemplates.Menu()` headers, one row
  per portion, with live stock left blank by default. Optional columns `Image file` (a name resolved against an uploaded
  zip) and `Subcategory` only if the owner needs them. Subcategory needs `Category.ParentId int?` (nullable, backward
  compatible).
- **Verification:** `ImportTests.ExportThenImport_IsANoOp` (0 to update).

---

## 4. Proposed design (minimal, backward compatible)

```csharp
// MenuItem
public bool ManuallyUnavailable { get; private set; }            // STK-004; IsAvailable stays as stored projection
// MenuItemPortion (DEC-1, only if the owner opts in)
public decimal StockUnitsPerPortion { get; private set; } = 1m;  // default 1 = today's behaviour, no data reinterpretation
// OrderItem
public bool IsShareLine { get; private set; }                    // STK-011
// Requests
CancelOrderRequest     { …; StockDisposition? Disposition }      // STK-001
CancelOrderItemRequest { …; StockDisposition? Disposition }      // STK-002
ImportMenuRequest      { …; bool ResetStock = false }            // STK-007
// Settings
SettingKeys.DefaultTaxId                                          // STK-006
// OrderStock
Task<AppError?> ReserveAsync(IEnumerable<OrderItem> items, CancellationToken ct, int? orderId = null); // sort ids, RETURNING, aggregate shortages
```
If DEC-1 is adopted, `OrderStock.Quantities` becomes `Sum(i.Quantity * (i.PortionStockUnits ?? 1))`, with a new frozen
`OrderItem.PortionStockUnits decimal?` and `StockRemaining` widened to `numeric(12,3)`. Existing rows read as 1, so no
data is reinterpreted. Recommend keeping integer portions unless the owner asks for weight.

Migration `Phase28_StockFlags`: add `MenuItems.ManuallyUnavailable` (backfill per STK-004),
`MenuItemPortions.StockUnitsPerPortion numeric(9,3) default 1`, `OrderItems.IsShareLine bool default false` (backfill
true where `ItemName LIKE 'Equal Share %'`).

## 5. Existing tests and gaps
| Test | Covers |
|---|---|
| `tests/HotelPOS.Application.Tests/Orders/StockRulesTests.cs:69` | Draft takes no stock, submit takes it once |
| `StockRulesTests.cs:88` | Append takes only the new qty |
| `StockRulesTests.cs:102` | Approximate never refuses, stops at 0 |
| `StockRulesTests.cs:118` | None mode leaves no ledger |
| `StockRulesTests.cs:130` | Line cancel restores only that line (asserts the restock this audit calls wrong when Preparing) |
| `StockRulesTests.cs:147` | Refill reopens a sold-out item; tracking-off needs the toggle (DEC-2) |
| `tests/HotelPOS.Api.Tests/StockRaceApiTests.cs:28` | 14 captains / 9 portions, no oversell, ledger matches |
| `tests/HotelPOS.Api.Tests/StockAcceptanceApiTests.cs:29` | 5 roles see the same counts |
| `tests/HotelPOS.Application.Tests/Orders/PortionOrderTests.cs` | Portion price snapshot and resolution |
| `tests/HotelPOS.Application.Tests/Import/ImportTests.cs` | Import planning and executing |

Gaps: cancel of Ready or Preparing with disposition, waste on a manually-off item, import undo after orders, blank-tax
import, re-import keeping live count, merge+submit stock, opposite-order deadlock, template header parity, export
round-trip.
