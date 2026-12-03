# PCG Android + shared client UI - code-completion notes

Mode: code only. No test written or run, no device, emulator or screenshot. Branch `feature/c-android` (worktree `HotelPOS-c-android`, from e865c0a). `src/HotelPOS.Desktop`, migrations and shared docs 03/07/28/31/32/33/39 not touched. No Android payment screen (BD-17). No hex literal in any Razor file (colours only through `tokens.css` variables).

## Commits (oldest first; hashes in `git log feature/c-android`)
1. shell follows the screen + route guard, Back stack for kitchen menu and bell, selected row, joined-table chairs query, safety poll, IME and pinch-zoom hardening (Phase 15/17 gaps)
2. recall approval sheet, amend Restock/Waste, ticket pane pickup kind + amendment history, KDS uncollected flash, bill print capability, device-credential sign-in messages (Phase 8/12 gaps)
3. StatusChip on chair nodes and floor tiles, semantic state colours for table cards and the connection pill, dark accents to 3:1 (Phase 13 gaps)
4. menu admin create / remove / tax / station / portions / option groups / picture (Phase 11 gap)
5. persistent menu cache across restarts (Phase 16/17 gap)
6. docs: this file

## Gaps closed - now "Coded (untested)"
Phase 15 / AND
- AND-006 mode switch: `ShellModes.ForRoute` makes the shell chrome follow the screen (kitchen routes = kitchen bar, floor routes = waiter bar, neutral pages keep the last shell, `ShellState.LastMode`). "Kitchen view" link in the waiter More sheet, "Waiter view" in the kitchen overflow menu.
- AND-006 route guard: `ShellModes.MayOpen` in `MainLayout`; a screen the permissions do not cover shows "Not available for your role" (`data-testid="route-denied"`) with a link to the user's start page. Floor routes need `tables.view`, kitchen routes `kitchen.operate`, `/menu-admin` `menu.manage` or `import.run`.
- Hardware Back: kitchen overflow menu (`.kds-menu`) and the notification drop-down are on the back stack (new `Services/BackLayer.cs`).
- Selected-row highlight: `TableCard` / `OrderCard` got `Selected` (class `selected`, `aria-current`); Tables and My orders pass it in master-detail.
- Builder `?chairs=`: table details writes `5` for this table and `7:3` (tableId:number) for a joined table; the builder maps against the whole group (`GroupChairs`).
- Two overlapping TableDetailsPage realtime subscriptions: `_disposed` guard (no subscribing after dispose while `StartAsync` awaited, no load after dispose).
- IME on older Android: `WindowSoftInputMode = AdjustResize` on the activity and the IME inset is added to the padding only on API 35+ (edge-to-edge), so no double gap before Android 15.
- Pinch zoom vs fixed bars: `viewport.js` publishes the visual viewport (`--vv-*`, `.vv-zoomed`) and `responsive.css` counter-scales top bar, bottom bar (phone) and sheet overlays while zoomed.
Phase 17
- Safety down-polling: `TableDetailsPage` and `OrderBuilderPage` poll every 15 s only while the live connection is not Connected (builder: table/chairs only, never the cart).
Phase 8 / 12
- Approval sheet for the kitchen recall (`Kitchen.RecallNeedsApproval`): first try without a token; on APPROVAL_REQUIRED/INVALID the existing `ManagerApprovalSheet` opens, token via `POST api/auth/approval` (action `void`), recall repeated with the token. `KitchenApi.RecallAsync(..., approval)` and `RequestApprovalTokenAsync` added.
- Amend gets the Restock/Waste choice (only for food the kitchen has not started, kinds Cancel and Fewer). See server dependency 1.
- `TicketDetailPane`: "Collected: <pickup kind>" and "Changes after it was sent" (count, plus the slip list when the server can give it - dependency 2). `KitchenRules.PickupText/AmendmentText` shared with the Picked strip.
- KDS card flash for uncollected food: `KitchenTicketUncollected` makes the card flash 8 s and keeps an outline while it stays Ready; reduced motion = static thicker outline.
- Device secret on Android login: the token transport already sent/stored id + secret (Phase 12); the sign-in screen now says plainly what DEVICE_SECRET_INVALID and DEVICE_NOT_ENROLLED mean. Realtime client: no change, see ruling 8.
- Bill capabilities: the only Android bill button (Preview / Print bill) follows `bill.print` from `GET api/bills/{id}/capabilities`; local rule while caps are not loaded.
Phase 13
- StatusChip on chair nodes (`ChairPicker`, chip replaces the self-drawn label) and floor-map tiles (new `Compact` icon-only chip); table cards, floor tiles (waiter.css) and the connection pill (app.css) colour from the semantic `--st-*` tokens.
- Reduced motion: the global rule in `tokens.css` already zeroes every animation and transition on Android (WebView); the new KDS flash has its own reduced-motion rule. The desktop progress bar / BusyOverlay are WPF (not mine).
- Dark theme: `--st-completed` #818CF8 and `--st-offline` #94A3B8 (both dark blocks) lift the dot/border accents above 3:1 on the dark surfaces.
Phase 11
- Menu admin: "New dish", full edit sheet (code, description, category, tax, kitchen station, packaging charge, goes-to-kitchen flag, several portions with default/active rows, option groups, picture add/change/remove), "Remove from menu" (server deactivation). New `MenuAdminApi` calls + `MenuItemForm`, `IFileHost.PickImageAsync` (default no-op; `MauiFileHost` uses the document picker).
Phase 16/17
- Persistent menu cache: `IMenuCacheStore` (no-op default, `MauiMenuCacheStore` writes a file in the app cache folder keyed by server address); after a restart `GetMenuAsync` revalidates with `?version=` (NotModified costs a few bytes).

## Not reached / left open
- "Show more" -> windowed list: left (ruling in p16 stands: CSS grid with variable columns, needs JS interop to virtualise safely).
- Option-group and option CRUD, tax/station CRUD, category CRUD, HSN/SAC and sort order on Android (a dish can only use existing ones); import column mapping step.
- Realtime client does not send the device secret (hub contract, c-secperf).
- Frequent chip / favourites items listed under Phase 7 are desktop-only gaps (c-desktop); Android already has both.
- Desktop-only items from the same lists (progress bar, BusyOverlay, forced-colours, Desktop table tiles) belong to c-desktop.
- No layout check at any width, no device/emulator run, no screenshot.

## Server dependencies
1. `AmendItemRequest.Disposition` (`StockDisposition?`): the server contract has no such field. The client sends it as an extra JSON property from a private record in `WaiterApi` only when the waiter picked one; an older server ignores it. When c-server adds the field with the name `Disposition`, nothing changes in the client; the private record can then be replaced by `request with { Disposition = ... }`.
2. `GET api/kitchen/orders/{ticketId}/amendments` -> `List<KitchenAmendmentDto>` (DTO exists, no read route does). Until it exists a failed call is treated as "no list" and the pane shows only "Changed N times".
3. `RecallRequest.Approval` and error codes APPROVAL_REQUIRED / APPROVAL_INVALID are already in the contract (used as is).
4. `GET api/bills/{id}/capabilities` with `bill.print` is already in the contract (used as is).

## Rulings (what - why - cost if wrong)
1. Ruling: shell mode follows the route, no persisted user choice - because a user holding both permissions gets the right chrome from notification deep links and the switch is just navigation - cost if wrong: a manager who always wants the waiter shell on `/settings` gets whichever shell they came from.
2. Ruling: the Kitchen -> waiter switch is offered only with `waiter.workspace` (the default Kitchen role also holds `tables.view`) - because a cook should not be offered the floor by default - cost if wrong: a kitchen-plus-floor custom role without `waiter.workspace` must type the route; `MayOpen` still lets them in.
3. Ruling: route guard is one central function in `MainLayout`, not a wrapper in each page - because 12 pages stay untouched and cannot be forgotten - cost if wrong: a new top-level route family must be added to `ShellModes.FamilyOf`.
4. Ruling: the amend Restock/Waste value travels as an extra property (private record) instead of editing `Contracts` - because c-server owns the contract wave and a second edit of `AmendItemRequest` is a certain merge conflict - cost if wrong: if c-server names the field differently the choice is silently ignored (server default by kitchen progress).
5. Ruling: amendment history reads a route that does not exist yet - because the slip rows exist only as `KitchenAmendmentDto` and the print documents - cost if wrong: one 404 per opened amended ticket until the route is added.
6. Ruling: uncollected state is kept in memory only (outline until the ticket leaves Ready or the page is reloaded) - because the DTO carries no "reminded" flag - cost if wrong: after an app restart the outline is gone until the next 5-minute reminder.
7. Ruling: the connection pill's "off" state uses the semantic Offline colours, not the danger red - because UIX-012 wants one state vocabulary and the offline banner carries the alarm - cost if wrong: a dropped connection is less loud in the top bar.
8. Ruling: no device secret on the realtime client - because Phase 12 documents that the hub trusts the access token's device claim and the secret is checked at sign-in - cost if wrong: c-secperf adding a hub check needs one query-string value in `WebRealtimeClient`.
9. Ruling: the menu cache only supplies the version for revalidation; the menu is never shown offline from the file - because stale prices and sold-out flags are worse than a clear "offline" - cost if wrong: a restart without network shows the old "cannot load" state instead of the last menu.
10. Ruling: pinch-zoom compensation is CSS-only and phone-width-only for the bars (rail layout not compensated) - because it cannot be verified without a device - cost if wrong: on a tablet the rail still scrolls with the zoomed page; remove the `.vv-zoomed` block to go back.
11. Ruling: IME inset applies on API 35+ only; below it the system resizes the window (`AdjustResize`) - because adding both doubled the gap - cost if wrong: a device on 14 whose WebView ignores `adjustResize` shows the keyboard over the field.
12. Ruling: "Remove from menu" is the server's deactivation (`DELETE api/menu-items/{id}`) - because sales history must keep the dish - cost if wrong: owners expecting a hard delete still see the dish under "Off the menu".
13. Ruling: dish pictures are chosen with the document picker and checked against `MenuLimits.MaxImageBytes` in the page - because no storage permission and no manifest change are needed - cost if wrong: a camera-only workflow needs `MediaPicker` and its permission.
14. Ruling: table cards / tiles keep Available = Ready and Occupied = Ordering hues (the earlier owner-pending ruling) - cost if wrong: UIX-012 stays partly open.

## Tests expected to break / need updating
- `WebPolishTests` / CSS contract tests that read `app.css` / `waiter.css` for exact `.conn.*`, `.table-card.st-*`, `.floor-tile.st-*` declarations (now `--st-*` tokens, `st-preparing` and `st-billing` split into two rules); `WebTokenContractTests` if it pins the dark `--st-completed` / `--st-offline` values.
- bUnit `KitchenPage` / `TicketCard` tests: recall for a user without a token now may open `ManagerApprovalSheet`; card markup has extra classes `uncollected` / `flash`; `TicketDetailPane` renders a pickup banner for Completed tickets and an extra `GET api/kitchen/orders/{id}/amendments` when `AmendmentCount > 0` (the fake handler must answer or fail).
- bUnit `ChairPicker` tests that assert the exact `.chair-status-label` text: it now wraps a `StatusChip` (icon + label from `StatusPresentation`; "Free" vs the old `ChairDto.StatusLabel` wording may differ).
- bUnit `FloorMap`: each tile has a compact `StatusChip` (extra `data-testid="status-badge"`).
- bUnit `TableDetailsPage`: one more GET `api/bills/{id}/capabilities` per bill load; the "Preview / Print bill" button hides when the answer lacks `bill.print`; chairs query token `tableId:number`; the 15 s timer needs a cancellable clock only if a test sets `Reconnecting`.
- bUnit `MainLayout` / shell tests: `Mode` is now route-derived; a user without `kitchen.operate` on `/kitchen` sees the denied card instead of the page; More sheet has a "Kitchen view" link for `kitchen.operate` holders; `NotificationBell` / `KitchenHeader` need an `IServiceProvider` (always present in bUnit).
- bUnit `SignIn`: DEVICE_SECRET_INVALID / DEVICE_NOT_ENROLLED messages.
- bUnit `MenuAdminPage`: the edit sheet markup changed (`menu-edit-*` ids kept, new ones for tax/station/portions); needs GET `api/taxes`, `api/stations`, `api/modifier-groups` stubs.
- `ConflictHandlingTests` and other code calling `new WaiterApi(new WebApiClient(...))`: still compile (new parameters are optional).
- Any test that registers the client services and resolves `IFileHost` mocks: `PickImageAsync` is a default interface member.
- Android MAUI build: `MauiFileHost`, `MauiMenuCacheStore` (new), `MainActivity`.

## Merge hot spots
- `TableDetailsPage.razor` and `OrderBuilderPage.razor` (c-server / c-secperf may also touch realtime and approval code): the `_disposed` guards, safety timers, amend disposition, bill caps and chairs mapping are small insertions near `OnInitializedAsync`, `Dispose`, `AmendLineAsync`, `LoadBillAsync`, `RefreshTableContextAsync`.
- `WaiterApi.cs` (amend overload, optional constructor parameters, disk-cache lines in `GetMenuAsync`), `KitchenApi.cs` (recall overload, approval token, amendments read), `KitchenRules.cs`.
- `WebRealtimeClient.cs` was not touched (c-secperf).
- `tokens.css` (two dark blocks + `--st-*` accent lines), `app.css` (`.conn*`), `waiter.css`, `kitchen.css`, `responsive.css`, `status-chip.css` (appended blocks).
- `MainLayout.razor` (mode, guard, More sheet link), `KitchenHeader.razor`, `NotificationBell.razor`, `MenuAdminPage.razor` (rewritten edit sheet and code block).

## Build
`dotnet build Restaurant_Pos/HotelPOS.sln` with `src/HotelPOS.Desktop/obj/Debug` deleted first: 0 errors, 12 warnings (test projects). Android (net10.0-android) compiled, including `MauiMenuCacheStore`, `MauiFileHost`, `MainActivity`. Not run: any test, the app, an emulator.
