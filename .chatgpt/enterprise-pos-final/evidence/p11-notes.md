# Phase 11 notes - menu, portions, live stock (code only, no tests written or run)

Branch `feature/p11`. Merged `feature/enterprise-restaurant-pos-final` (Phases 1-10, d6ac43f) into it cleanly (no conflicts, merge commit ddfd52d).

## Commits
| Commit | What |
|---|---|
| 177f32a | (earlier agent) cancel disposition by kitchen progress, `ManuallyUnavailable`, atomic deterministic `OrderStock.ReserveAsync` with all shortages, tracking-off ledger row (STK-001/002/004/008/009, BD-19/20/21) |
| ddfd52d | merge of Phases 1-10 |
| f0d3839 | import: default tax, `ResetStock`, ledger-safe undo, menu export, template parity (STK-005/006/007/010/012, BD-22) |
| b82629a | docs: docs/07 import columns and ops/12 portions import (STK-010) |
| 9b0c0c4 | live stock event `StockChanged` + Desktop/Android patch in place, Android sold-out switch, Desktop import wizard reset/export, stock ledger labels |

## IDs now "Coded (untested)"
STK-001, STK-002, STK-004, STK-005, STK-006, STK-007, STK-008, STK-009, STK-010, STK-012. (STK-003 and STK-011 were fixed in Phases 2B/5 and are untouched; share lines are still excluded by `OrderStock.Quantities`.)
Also BD-19 (column only, no UI), BD-20, BD-21, BD-22.

## Schema changes NEEDING A MIGRATION (suggested name `Phase411_StockFlags`; I did not create it)
1. `MenuItems.ManuallyUnavailable boolean NOT NULL DEFAULT false`.
   Backfill (STK-004): `UPDATE "MenuItems" SET "ManuallyUnavailable" = true WHERE "IsAvailable" = false AND ("StockMode" = 0 OR "StockRemaining" > 0);`
   (a dish that is off while it has stock, or is not counted, was switched off by hand; a counted dish at 0 is "run out", not manual.)
2. `MenuItemPortions.StockUnitsPerPortion numeric(9,3) NOT NULL DEFAULT 1` (BD-19; nothing reads it yet). No backfill.
3. `StockMovements` check `CK_StockMovements_Type`: replace `"Type" BETWEEN 1 AND 6` with `"Type" BETWEEN 1 AND 7` (new `PreparedCancelled = 7`).
4. Seed (no migration, `DbSeeder.SeedSettingsAsync` adds missing keys): setting `Billing.DefaultTaxId` (Int, "0" = none, public).
No other table, column or index is added in this phase. (`OrderItems.IsShareLine` is Phase 5; `MenuItems.RequiresPreparation` is Phase 9 - not touched.)

## API / contract / event changes (for doc 28)
- Contracts: `CancelOrderRequest.Disposition` and `CancelOrderItemRequest.Disposition` (`StockDisposition?`, null = by kitchen progress); `MenuItemDto.ManuallyUnavailable`, `MenuEntryDto.ManuallyUnavailable`; `StockOverviewRowDto.ManuallyUnavailable`; `StockShortageDto` (returned as `Data` of the BUSINESS_RULE error when a send is short: every short dish at once); `StockMovementType.PreparedCancelled = 7` (enum append); `StockLevelDto`, `MenuStockPatch` (new, `Contracts/Menu`); `ImportPreviewDto.StockCountsDiffer`; `MenuImportColumns.Headers`; `SettingKeys.DefaultTaxId = "Billing.DefaultTaxId"`.
- Realtime: new event `StockChanged` (`StockChangedEvent { MenuVersion, Levels[] }`), audience All, queued just before `MenuChanged` of the same menu version. `MenuChanged` is still sent for every stock change, so old clients keep working. New clients patch their menu in place when they are exactly one version behind and skip the reload.
- Endpoints: `POST api/import/apply` and `preview` accept form field `resetStock` (default false). New `GET api/import/menu-export?includeStock=false` (permission `import.run`, CSV, one row per portion, import's own columns). Appended to `authorization-matrix.txt`: `AM---  GET  api/import/menu-export`.
- Behaviour: import of a NEW dish with blank Tax uses `Billing.DefaultTaxId`; with none set (or inactive tax) the row is refused with a Tax error. Existing dish with blank tax keeps its tax.
- Behaviour: stock columns of the sheet are ignored for dishes that already have a count unless `resetStock=true`. Import "Available = Yes" does not switch a hand-switched-off dish back on unless `resetStock`.
- Behaviour: undo of a menu import never deletes ledger rows; it writes one `Adjustment` row "Import #N undone" that takes back what the import changed and keeps sales made since.
- Clients: Desktop import wizard has "Reset stock counts" (shown only when the file would change a live count) and "Export current menu". Android Stock page has a Switch off / Switch on button and a "Switched off" chip (new `KitchenApi.SetAvailabilityAsync`); both clients apply `StockChanged` live (`MenuCache`, `WaiterApi.ApplyStock`, `StockPage`). Desktop stock ledger labels `PreparedCancelled` as "Cancelled after cooking" with a filter; stock status shows "Switched off" for a hand-switched dish. `Billing.DefaultTaxId` is in the Desktop Settings "Orders and billing" section.

## Rulings
- Ruling: undo takes back the import's net effect on the count (sum of its own ledger rows) instead of restoring the pre-import snapshot or refusing - sales since the import stay counted and ledger Previous/Changed/New still reconcile; the audit's two options each lose either sales or the undo. Cost if wrong: undo of a stock import after heavy trading leaves a lower count than the owner expects (never negative: floored at 0).
- Ruling: a menu item created by an import and then undone is deactivated, not deleted, when its Opening row exists (ledger rows are no longer removed). Cost if wrong: an undone import leaves hidden inactive dishes; they can be deleted by hand.
- Ruling: blank Tax on a NEW dish with no default tax set is refused (BD-22 "refuses"), not warned. Cost if wrong: owners with only 0%-GST dishes must set the default tax to a 0% tax once.
- Ruling: `Billing.DefaultTaxId` is a plain Int setting (0 = none) rather than a picker; no existence check at save time, the importer validates it (active tax) every time.
- Ruling: sheet "Available" column is the MANUAL switch (STK-004): "No" always switches off; "Yes" never overrides a kitchen switch-off unless `resetStock`. Count-based sold-out is no longer written into the manual flag by import.
- Ruling: export is CSV (the importer reads CSV) with the live count left blank by default, so a re-import is a no-op and cannot reset counts. `Image file` and `Subcategory` columns are NOT added (STK-012 says only if the owner needs them; `Category.ParentId` would be a schema change). Export permission is `import.run`.
- Ruling: cancel dialogs (Desktop table details, Android waiter) send no disposition, so the server decides by kitchen progress (BD-21 default); explicit Restock/Waste is available through the API for a later "supervisor chooses" dialog. Cost if wrong: a supervisor cannot choose Waste for an unstarted dish from the UI.
- Ruling: live stock uses a new additive event rather than changing `MenuChanged`'s shape (old clients/hub routes keep working). Version rule: patch only when local version == event version - 1 (menu writes are serialised by the version row lock).
- Ruling: Android admin screens for menu/categories are unchanged: there is no menu-admin or import page on Android (Windows-only admin, as before); Android got the stock switch and live counts.

## Existing tests expected to break (not run)
- Application.Tests Import: any test that imports NEW dishes with a blank Tax and no default tax (now refused); undo tests that expect ledger rows deleted / count restored to the pre-import snapshot; re-import tests that expect stock columns to overwrite live counts; tests calling `ImportExecutor.ApplyMenuAsync(batch, rows, ct)` (new `resetStock` parameter) or constructing `ImportPlan<T>`/`ImportFileRequest` positionally (both gained a trailing optional member, so only reflection-style use breaks); a test comparing template headers to the old literal list.
- Application.Tests `StockRulesTests`: the cancel-a-Preparing-line test that asserts a restock (STK-002 now writes off), cancel of a Ready order restocking, and tests relying on `IsAvailable` being rewritten from the count on waste/correction (STK-004).
- Api.Tests `StockRaceApiTests` / `StockAcceptanceApiTests`: error text and `Data` of a refused send changed (all shortages listed, "has just run out"); a test of the first-shortage-only message.
- Api.Tests authorization matrix: regenerated line added for `api/import/menu-export` (should pass); any test that asserts the full `HubEvents` list.
- Desktop.Tests: `KitchenStockViewModel` movement-filter count (one more kind); `ScreenRenderingTests` import wizard snapshot (new buttons/checkbox, hidden by default); any substitute of `IImportApi` still works (the old `ApplyAsync` overload is unchanged and used when "Reset stock counts" is off).
- Client tests: Stock page markup tests (new `stock-switch` button).

## Gaps
- No migration created (listed above) - the app will not run against an existing database until the integrator adds `Phase411_StockFlags`.
- No tests written; STK-005/006/007/012 flows, the live event and the Android switch are unexercised.
- Overview (`GetStockOverview`) still lists only counted dishes, so an uncounted dish switched off by hand is not on the Desktop stock dashboard (it is on the Android stock page and the menu admin grid).
- Menu admin grid on Desktop still shows one IN STOCK tick (effective state); it does not distinguish "switched off" from "run out" (the sold-out button's server reply says which).
- No Desktop/Android dialog for choosing Restock/Waste on cancel; no weight-based portion stock UI (BD-19: column only).
- Import still publishes only `MenuChanged` (full reload) - not `StockChanged`.
- `Category.ParentId` (subcategory) and image columns not built (see ruling).
