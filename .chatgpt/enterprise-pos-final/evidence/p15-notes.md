# Phase 15 - Android phone/tablet responsive (AND-001..007) + Android UI gaps from earlier phases - evidence notes

Mode: code only (Owner directive 2026-12-03). No tests written or run, no device or emulator, no screenshots. Whole solution builds (see Build). No EF migration, no server change, no new route. Branch `feature/p15` (worktree `HotelPOS-p15`, from 6c9472e). Desktop (`HotelPOS.Desktop`) not touched.

## Commits
- 21749db feat(android): responsive shell (rail, master-detail, two-pane builder), IME insets, zoom, sheet back stack (AND-001..005, AND-007)
- 29c744a feat(android): manager approval sheet, Restock/Waste choice on cancel, capabilities on line buttons (Phase 8/11/12 gaps)
- 2b413c2 feat(android): Change seats (Moved) sheet, order builder offers chairs of joined tables (Phase 4/5 gaps)
- feat(android): menu setup and import screens (`/menu-admin`) - hash in `git log`
- docs(phase15): evidence notes (this file, committed last)

## IDs now "Coded (untested)"
- AND-001 navigation rail 72 px from 600 px (same five items, navy sidebar tokens), bottom bar below 600.
- AND-002 order builder two panes (menu | cart with the review step in place) from 1024 px; master-detail (list | selected table / order) on Tables and My orders from 720 px.
- AND-003 top bar overflow: connection pill is one dot under 420 px (word kept in aria-label/title), kitchen bar keeps one nav link under 400 px, 44 px icon buttons under 360 px.
- AND-004 keyboard insets: the content view's bottom padding is the keyboard height while it is up; focused field scrolled into view.
- AND-005 type in rem (overlay in `responsive.css`), WebView TextZoom follows the system font size capped at 130 %, pinch zoom allowed (`maximum-scale` removed), double-tap zoom off.
- AND-007 hardware Back closes the top sheet / drawer first (back stack in `ShellState`, consulted by `MainActivity`).
- AND-006 only in part: the More sheet shows all roles (was the first). No mode switcher, no route guards - NOT done.
- AND-008 was Phase 13 (reduced motion); untouched here.
- Gap items now coded (see "Part B"): SEC-008 follow-up (line buttons from capabilities), KIT-006/ORD-006/ORD-007 approval on Android, STK-001/002 Restock/Waste choice, Phase 11 Android menu admin + import, Phase 4/5 seat change "Moved", Phase 5 builder chairs across joined tables.

## What was built (A)
Breakpoints (same numbers in CSS and C#): under 600 phone, 600-1023 tablet, 1024 and up large tablet; 720 is the master-detail step.
- NEW `Client.Shared/wwwroot/css/responsive.css` (linked LAST in `HotelPOS.Android/wwwroot/index.html`): rem type overlay, rail grid for `.shell.waiter` from 600 px (topbar and page in the content column, `.bottomnav` becomes the rail via grid area), pill/bar overflow rules, `.master-detail` / `.md-*`, `.builder-split` / `.builder-cart`, kitchen board columns (1 column under 600, 2 columns 600-899 with Ready full width underneath, 3 from 900), larger ticket text from 1024, `scroll-padding-bottom` for focused fields. Colours only through tokens (`--sidebar*` for the rail). No hex.
- NEW `Services/ViewportState.cs` (scoped, registered in `AddHotelPosClient`): width from `hotelposViewport.watch` (viewport.js; matchMedia on 600/720/1024), flags `HasRail`, `SplitPane`, `TwoPaneBuilder`, event `Changed` only when a flag flips. Width 0 (not measured, or a host without the script) answers like a phone. Pages read it through `IServiceProvider.GetService`, so a host without it (unit tests) keeps the old layout.
- `MainLayout` starts the watcher on first render; More sheet lists all roles.
- `OrderBuilderPage`: the review sheet body is now one `RenderFragment ReviewBody`; below 1024 it is the BottomSheet as before, from 1024 it is an `<aside class="builder-cart">` beside the menu (CartBar hidden, "Add more items" hidden, refusal banner shown inside the pane). Wrapper divs have no class below 1024.
- `TablesPage` and `MyOrdersPage`: from 720 px a tap selects (no navigation) and the existing `TableDetailsPage` is drawn in the right pane with the new `Embedded` parameter (it then does not touch the shell title/back button). Below 720 nothing changes.
- AND-007: `ShellState.PushBack/HandleBackAsync/BackDepth`; `BottomSheet` and `DetailPane` register while open (optional lookup, so tests without ShellState still render); Android `AppState.BackHandler` set by `Routes.razor`; `MainActivity` asks it before `WebView.GoBack()`.
- AND-004: `MainActivity.SystemBarsPadding` includes `WindowInsetsCompat.Type.Ime()` (bottom = max(bars, ime)); `viewport.js` scrolls a focused input into view after 320 ms.
- AND-005: `MainPage` sets `TextZoom = clamp(fontScale*100, 100, 130)`, `SetSupportZoom`, `BuiltInZoomControls` (no on-screen zoom buttons). `index.html` viewport lost `maximum-scale=1.0`.
- `ConnectionPill` got `role="status"` and an aria-label with the state word.

## Part B - Android UI gaps (all six reached)
1. Manager approval (Phase 8 gap): NEW `Shared/ManagerApprovalSheet.razor`. `TableDetailsPage` cancel order / cancel line / amend line now try without approval first; when the dish is Preparing/Ready and the server answers FORBIDDEN / APPROVAL_*, the sheet asks for a manager's username and password, `WaiterApi.RequestApprovalTokenAsync` (`POST api/auth/approval`, action `void`, no entity id - same as the desktop for kitchen actions), then the same call is repeated with the single-use token. The reason is checked before the first attempt (the token is spent even when validation then fails). Wrong credentials stay in the sheet with the same messages as the desktop. The password is cleared from the component after submit and sent only to the approval endpoint.
2. Restock / Waste (Phase 11 gap): "Automatic / Put back on stock / Write off" segmented control on the cancel-order sheet and, for a dish the kitchen has not started, on the cancel-line sheet (started dishes are always written off by the server). `WaiterApi.CancelOrderAsync/CancelItemAsync` overloads carry `Disposition` and `Approval`.
3. Android menu admin + import (Phase 11 gap): NEW route `/menu-admin` (`Pages/Admin/MenuAdminPage.razor`), in the More sheet as "Menu setup" for `menu.manage` or `import.run`. Dishes: search, category chips, edit sheet (name, category, price, on the menu, sold-out switch through the existing availability endpoint). Import: choose file (system picker), preview counts and the first 8 row errors, skip-invalid, reset-stock (only when counts differ), apply, undo last import, share the blank template or the live menu CSV. NEW `Services/MenuAdminApi.cs` (+ `IFileHost`, `PickedFile`, `NoFileHost`), `WebApiClient.UploadAsync` (multipart, byte array so the 401 retry can resend) and `DownloadAsync` (any file type); Android `Services/MauiFileHost.cs` (FilePicker, Share) registered in `MauiProgram`.
4. Seat change "Moved" (Phase 4/5 gap): "Change seats" action on table details: tap the chairs the party leaves and the free chairs it takes (this table and joined tables), `POST api/orders/{id}/chairs/change` with reason Moved. Release chair (reason Left) already existed on Android; unchanged.
5. Capabilities (Phase 12 gap): line Cancel/Change buttons now follow `order.cancel-item` / `order.amend-item`, and Withdraw bill, Add supplemental, Mark departed follow `order.withdraw-bill`, `order.add-supplemental`, `order.mark-departed`; the local rule is the fallback while capabilities are not loaded (older server). The per-dish state (what the kitchen did with this line) stays a local rule.
6. Builder chairs across joined tables (Phase 5 gap): the builder loads the joined tables, passes them to `ChairPicker` (which already drew companion blocks), and free/taken/selected chair logic and draft restore use the whole group's chairs.
Not changed on purpose: no payment, bill or cash screen on Android (BD-17).

## Rulings
1. Ruling: the rem type scale is an overlay in `responsive.css`; `tokens.css` keeps the px values - because `WebTokenContractTests` pins `--touch: 48px` and the desktop twin tokens in the first `:root` block - cost if wrong: two places to edit a size until the contract test is changed to read rem.
2. Ruling: the rail is CSS-only (grid areas on the existing markup) and C# only decides panes (`ViewportState`) - because the bottom bar markup and its tests stay valid and a missed JS call degrades to the phone layout - cost if wrong: a window between 600 and 719 px that JS never reported would show the rail but single-pane lists (harmless).
3. Ruling: master-detail embeds the existing `TableDetailsPage` (new `Embedded` parameter) instead of writing a second summary pane - because the order actions, realtime refresh and capabilities are all there - cost if wrong: the page's own heavy markup sits in a 360-600 px pane; actions that navigate (builder) leave the list, and the selection is lost when coming back.
4. Ruling: two-pane builder from 1024 px, master-detail from 720 px (the brief says 600-1023 for master-detail) - because a 72 px rail plus a list and a useful pane needs about 650 px of content width - cost if wrong: 600-719 px devices are single-pane (the phone flow).
5. Ruling: pinch zoom is on (no `maximum-scale`), double-tap zoom is off (`touch-action: manipulation`), TextZoom capped at 130 % - because the brief says allow zoom and fixed-height bars must keep fitting - cost if wrong: a staff member with a 200 % system font gets 130 % text and must pinch.
6. Ruling: the connection pill is dot-only for every state under 420 px (the audit's fix), the word lives in aria-label/title and in the offline banner - cost if wrong: a reconnecting phone shows only an amber dot.
7. Ruling: the Android approval sheet is for kitchen-line actions only (action type `void`, no entity id) and does not read or write any bill or payment - because BD-17 keeps payments off Android and the server's cancel/amend commands accept exactly that token - cost if wrong: the owner may want approvals off the phone altogether (remove the component call; the server refusal text then shows as before).
8. Ruling: the approval sheet opens only for started dishes (ticket Preparing/Ready) when the server says FORBIDDEN / APPROVAL_*; FORBIDDEN for other reasons (not your order) is shown as the server's message - because the server answers FORBIDDEN, not APPROVAL_REQUIRED, for "only a manager can cancel it" - cost if wrong: a manager-only refusal for a dish whose ticket status the page does not know shows a toast instead of the sheet.
9. Ruling: cancel-order shows the Restock/Waste control to everyone who can cancel; the server alone decides what is allowed - because the API has no extra permission for it and BD-21's "kitchen/supervisor chooses" is a policy, not a rule the server enforces - cost if wrong: a waiter can pick "Write off" for an unstarted order; add a permission check server-side.
10. Ruling: menu edit changes name, category, price, on-menu and the sold-out switch only; portions, modifiers, tax, station, images stay as the server has them (`Portions = null`) - because a blind full editor on a phone is the riskiest part to write without a run - cost if wrong: owners still use Windows for those fields; a dish with several portions changes only its default portion's price here.
11. Ruling: files for the import come from the system picker and leave through the share sheet (no storage permission, no new manifest entry) - cost if wrong: "Save to device" needs a destination chosen in the share sheet (Drive, Files).
12. Ruling: "Change seats" uses the existing `/chairs/change` route and `order.add-items` / `order.release-chair` capability as its gate (there is no capability named for it) - cost if wrong: the button shows where the server then refuses; the toast says why.
13. Ruling: no icons were added (`Icon.Paths` parity with the desktop is tested); the import buttons reuse "plus" and "send" - cost if wrong: swap two names once the icons exist on both clients.

## Tests expected to break / need updating (Phase 19)
- `ShellTests` / `AccessibilityFollowUpTests` (bottom nav selectors `nav.bottomnav > *`, `a`): markup unchanged, should pass; the More sheet role line now joins all roles (`MainLayout`): any test asserting the first role only still passes for single-role users.
- bUnit pages that render `BottomSheet` / `DetailPane` / `MainLayout`: new injected `IServiceProvider` (always available in bUnit) and optional `ViewportState`/`ShellState`; `MainLayout` calls `IJSRuntime` once after first render (loose JSInterop returns 0, strict mode throws inside a try/catch in `ViewportState` - OK).
- `OrderBuilderPage` tests: the review sheet content is now rendered through `ReviewBody`; the DOM inside `.sheet` is the same, but the page has two classless wrapper divs around the menu. Tests that count direct children of the page root or assert `.cart-bar` as a sibling of `.items` may fail.
- `TableDetailsPage` tests: `cancel` flows now take the `RunWithApprovalAsync` path (same toasts); a test that cancels a Preparing line as a waiter now sees the approval sheet instead of an error toast; capability-driven visibility of Cancel line / Change / Withdraw / Supplemental / Departed when `GetOrderCapabilitiesAsync` is stubbed.
- `ConnectionPill` tests that assert the exact title text (`Real-time connection`) - now `Real-time connection: <state>`.
- `WebPolishTests` (reads `app.css`, `kitchen.css`): untouched files; `WebTokenContractTests` untouched files (`tokens.css` not edited); the Razor hex rule holds (no `#rrggbb` in any new Razor file; checked by reading).
- A new CSS contract test should cover `responsive.css` (no `:has(`, token-only colours, the three breakpoints).
- Android MAUI build is part of the solution; nothing in tests references `MainActivity`.

## New routes
- Client route `/menu-admin` (Android/shared app). No new API route; `authorization-matrix.txt` is unchanged. Existing routes newly called from Android: `POST api/auth/approval`, `GET/PUT api/menu-items`, `GET api/categories`, `POST api/import/preview|apply|undo`, `GET api/import/last|template|menu-export`, `POST api/orders/{id}/chairs/change` with reason Moved, `POST api/orders/{id}/cancel` and `.../items/{id}/cancel` with Approval/Disposition.

## Not reached / gaps
- No layout-audit run, no emulator screenshots, no device check of any of this (plan evidence: 9 viewports + 3 emulator shots). Everything above is read-and-compile verified only.
- AND-006: no waiter+kitchen mode switch, no route guards ("not available for your role" state).
- Hardware Back: only layers drawn by `BottomSheet` / `DetailPane` are on the back stack (this includes `TablePickerSheet`, `ItemOptionsSheet`, `CombineOrdersSheet`); the kitchen overflow menu (`.kds-menu`) and the notification dropdown are not, so Back still leaves the page while one of them is open.
- Pinch zoom on a POS page changes the layout viewport only visually; fixed bars scroll with the zoomed content on some WebViews. Verify on a device.
- The IME fix assumes the activity receives IME insets with edge-to-edge (Android 15 / target 35). On older Android with `adjustResize` the window may already be resized, so padding and resize could both apply (extra space above the keyboard). UNCONFIRMED.
- Master-detail pane keeps its selection only while the page is alive; no selected-row highlight on table cards (`.selected` CSS exists, `TableCard`/`OrderCard` have no parameter for it).
- Menu admin: no create, delete, image, portion, modifier, category, tax or station editing; import has no column mapping step (server guess only) and no customers import; no stock count editing besides the existing Stock page.
- The approval sheet is not used for the kitchen recall approval (`Kitchen.RecallNeedsApproval`) or any other approval; only cancel/amend of started dishes.
- Amend (fewer / cancel via the Change sheet) has no Restock/Waste choice: `AmendItemRequest` has no disposition.
- Bill capabilities (`GET api/bills/{id}/capabilities`) are still unused: Android has no bill actions (BD-17).
- Builder: the `?chairs=` query still maps chair numbers on the primary table only; chair numbers in `SelectedChairNumbers` can repeat across joined tables (labels in the picker carry the table code).
- Master-detail embeds `TableDetailsPage`: two `TableDetailsPage` realtime subscriptions can exist while switching quickly (the old one is disposed with its `@key`).

## Build
`dotnet build Restaurant_Pos/HotelPOS.sln` from the worktree (Desktop `obj/Debug` deleted first, BG1002): 0 errors, 12 warnings (test projects; production projects build with warnings as errors). The Android project (net10.0-android) was compiled in that build, including `MainActivity`, `MainPage`, `Routes.razor` and `MauiFileHost`. Not run: any test, the app, an emulator.
