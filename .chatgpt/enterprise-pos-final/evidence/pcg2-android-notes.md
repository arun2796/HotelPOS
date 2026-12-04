# PCG2 Android + shared client - code-completion leftovers

Mode: code only. No test written or run, no device, emulator or screenshot. Branch `feature/c2-android` (worktree `HotelPOS-c2-android`, from 8b67504). `src/HotelPOS.Desktop`, migrations and shared docs 03/07/28/31/32/33/39 not touched. No Android payment screen (BD-17). No hex literal in any Razor file.

## Commits (oldest first)
1. `675d987` windowed menu grid in the order builder (replaces "Show more")
2. `a883e9a` menu admin: option groups (with options), taxes, stations
3. `a023d27` realtime client sends the device id and secret on the hub handshake
4. docs: this file

## Items closed - "Coded (untested)"
1. Windowed menu (Phase 16/17 "Show more" gap). `OrderBuilderPage` no longer pages by 60. The memoised `Visible` list (category / Favourites / Frequent / search logic untouched) is chunked into rows of N cards and rendered by Blazor `Virtualize` (`ItemsProvider`, fixed `ItemSize` = 176 px card row + 10 px gap) so a 1000-dish menu builds only the rows near the viewport (+3 overscan). N comes from `wwwroot/js/menugrid.js` (ResizeObserver on the grid, reads `--menu-card-min` / `--menu-gap`) through `MenuGridWatcher`; default 2 columns when the script is missing. Row height is passed from the page as `--menu-row-h`, so C# and CSS cannot drift. CSS: `.items-virtual` / `.items-row` in `waiter.css` (picture flexes, text block fixed 4.4em); the three `.items` breakpoint rules now set `--menu-card-min` instead of repeating the grid template. A new chip, search text or column count remounts the window (scroll resets); a pin / sold-out change refreshes it in place (`RefreshDataAsync`). `index.html` of the Android host loads `menugrid.js`.
2. Menu admin completeness (Phase 11 gap). `/menu-admin` gets tabs Options, Taxes, Stations next to Dishes / Import:
   - Options (`menu.manage`): create / edit / switch off an option group (name, pick at least / at most), add / edit / switch off its options (name, extra price incl. negative, on). Routes `api/modifier-groups` (+ `/options`).
   - Taxes (`billing.setup.manage`): create / edit (name, code, rate 0-100) / switch off. `api/taxes`.
   - Stations (`menu.stations.manage`): create / edit (name, code, screen order, pickup reminder blank = shop setting) / switch off. `api/stations`.
   Components: `Shared/OptionGroupSetupPanel.razor`, `TaxSetupPanel.razor`, `StationSetupPanel.razor`; API calls added to `MenuAdminApi`. Lists use `includeInactive=true` so a switched-off row can be switched on again. The dish form re-reads its pick lists after any change (`InvalidateLookups`). `ShellModes.MayOpen` and the More-sheet link now also admit holders of `billing.setup.manage` / `menu.stations.manage`; the page shows only the tabs the user's permissions cover.
3. Realtime device secret (Phase 12 / SEC-001). `WebRealtimeClient` takes an optional `ISecureTokenStore` and, before building the connection, reads the stored device credential and sets `X-Device-Id` and `X-Device-Secret` (the `PosHeaders` the Desktop `RealtimeClient` sends and `RestaurantHub` checks) on the handshake. No store / unreadable store = no headers (hub then falls back to the token's device claim, as before). Ruling 8 of pcg-android-notes is superseded.

## Not reached / skipped (no server route or out of scope)
- Category CRUD (`api/categories` has POST/PUT/DELETE; not in this task's list), HSN/SAC and sort order editing on a dish, import column-mapping step.
- Permanent (hard) delete of option groups, taxes, stations: the server only deactivates (DELETE = deactivate); there is no hard-delete route. Reordering options by drag: only `SortOrder` is kept (new options go last).
- Any layout check, device or emulator run, screenshot, real 1000-dish scroll measurement.

## Rulings (what - why - cost if wrong)
1. Ruling: windowing is rows-of-N with a JS column count, not CSS auto-fill - because `Virtualize` needs a fixed item height and the old grid had variable columns and aspect-ratio cards - cost if wrong: if the WebView's ResizeObserver misreports width the last column can wrap or leave a gap; fix by returning a smaller count in `menugrid.js`.
2. Ruling: fixed card height (176 px row, text block 4.4em, picture takes the rest) - because spacer maths needs equal rows - cost if wrong: a long portion / stock hint row is clipped (card text block is `overflow: hidden`) or the picture looks short at large fonts; change `MenuRowHeight`.
3. Ruling: removed "Show more" without a fallback button - because the window renders every dish eventually by scrolling - cost if wrong: a host whose JS interop for `Virtualize` fails shows an empty grid; there is no non-JS path.
4. Ruling: option rows are edited inline with a per-row Save (not a second sheet) - because two stacked bottom sheets are untested - cost if wrong: unsaved row edits are lost when the sheet closes.
5. Ruling: "Switch off" labels instead of "Delete" for tax / station / option group / option - because the server only deactivates and past bills / orders reference them - cost if wrong: owners expecting removal still see the row under Off.
6. Ruling: a blank pickup reminder on an edit sends -1 only when the station had its own value - because the server treats null as "keep" and negative as "clear" - cost if wrong: an unchanged blank would keep working either way.
7. Ruling: the secret is read once when the connection is built, not on each reconnect - because `WithUrl` headers are fixed per connection and Android re-enrolment only happens at sign-in (which restarts the connection) - cost if wrong: a secret rotated while the app stays signed in needs a restart of the live connection.
8. Ruling: tax / station tabs follow their own server permissions, not `menu.manage` - because the server policies differ (`billing.setup.manage`, `menu.stations.manage`) - cost if wrong: a custom role with `menu.manage` only sees Options but not Taxes / Stations (matches the server).

## Tests expected to break / need updating
- Any bUnit test of `OrderBuilderPage` that counts `[data-testid=menu-item]` cards or clicks `menu-show-more` (FavouritesTests, PortionScreensTests, WaiterScreensTests, WaiterAppendRulesScreensTests, WaiterDraftIdentityScreensTests, WaiterPendingDraftScreensTests, WebUiFixTests): cards now render inside `Virtualize` rows; bUnit needs `JSInterop.Mode = Loose` plus Virtualize's `IntersectionObserver` setup, and `hotelposMenuGrid.watch` returning a column count (default 2 when unset); `menu-show-more` no longer exists.
- Tests that assert the exact `.items` grid declaration in `app.css` / `responsive.css` (WebPolishTests / CSS contract tests): now `minmax(var(--menu-card-min), 1fr)`.
- bUnit `MenuAdminPage`: extra tabs (Options / Taxes / Stations by permission); the first tab is now the first permitted one; users with only `billing.setup.manage` / `menu.stations.manage` may now open the page; `ShellModes` / `MainLayout` tests for the More link.
- Tests that construct `WebRealtimeClient` still compile (new parameter optional); a test for the handshake headers needs a fake `ISecureTokenStore`.

## Merge hot spots
- `OrderBuilderPage.razor` (menu grid markup + `@code` paging block) - also touched by other builder work.
- `MenuAdminPage.razor` (tabs, `TabItems`, access check) and `ShellMode.cs` / `MainLayout.razor` (permission lists).
- `MenuAdminApi.cs` (appended block before `UploadImageAsync`), `WebRealtimeClient.cs` (ctor and `StartAsync`), `app.css` / `responsive.css` (`.items` rules), `waiter.css` (appended block), Android `index.html` (script tag).
