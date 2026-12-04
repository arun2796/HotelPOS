# 22 Android (MAUI Blazor Hybrid) shell and responsive design — source audit

Read-only source review of `src/HotelPOS.Android` + shared Razor `src/HotelPOS.Client.Shared` @ `6e770eb`. No device/emulator run; pixel figures are computed from CSS. Viewports considered: 320×568, 360×640/800, 390×844, 412×915, 600×960, 800×1280, 1024×768, 1280×800.

## 1. Shell as built
- Host: `MainActivity` (`Platforms/Android/MainActivity.cs`) — `ConfigChanges` include Orientation/ScreenSize (`:13`, so rotation does not recreate the WebView); keep-screen-on (`:24`); edge-to-edge insets applied as content padding for **SystemBars | DisplayCutout only** (`:146-158`); hardware Back walks WebView history, else `MoveTaskToBack` (`:111-120`).
- `index.html:6` viewport `width=device-width, maximum-scale=1.0, viewport-fit=cover, interactive-widget=resizes-content`; `MainPage.xaml.cs:13` `MixedContentMode=AlwaysAllow`.
- Routing `Routes.razor`: session restore capped at 5 s (`:53-57`), `AuthorizeRouteView` with sign-in/server redirects, pending notification route (`:78-85`).
- Layout `Layout/MainLayout.razor`: one `topbar` (back or brand, title/subtitle, kitchen headnav + clock, `ConnectionPill`, `NotificationBell`, `ThemeToggle`, avatar) (`:12-53`); waiter **bottom nav** Home / Tables / Orders / New order (sheet) / More (sheet) (`:59-73`); kitchen has no bottom nav (`:28-37`).
- Mode selection `Services/ShellMode.cs:20-28`: Kitchen if `kitchen.operate` and (Kitchen role or no `tables.view`); else Waiter if `tables.view`; else "use the desktop" card (`Pages/Home.razor:10-17`).
- CSS: `tokens.css` (shared palette, spacing `--sp-1..6` = 4/8/12/16/24/32, light/dark), `app.css` (shell `100dvh` flex column, `.page` the only scroller `:35-46`), `waiter.css`, `kitchen.css`. Breakpoints used: 420, 479/480, 599/600, 720, 900, 1024, 1100, 1280, 1600.

## 2. Page inventory and navigation per role
| Route | Page | Shell mode / entry | Notes |
|---|---|---|---|
| `/server` | `HotelPOS.Android/Pages/ServerPage.razor` | EmptyLayout, first run / More → Change server | address validated by `ServerAddress.TryNormalize` |
| `/signin` | `Pages/SignIn.razor` | EmptyLayout | |
| `/change-password` | `Pages/ChangePassword.razor` | EmptyLayout, forced when `MustChangePassword` (`MainLayout.razor:133-139`) | |
| `/` | `Pages/Home.razor` | router to `/home` or `/kitchen` | non waiter/kitchen users get a "use the desktop" card |
| `/home` | `Pages/Waiter/HomePage.razor` | Waiter · bottom nav Home | KPIs, debounced refresh |
| `/tables` | `Pages/Waiter/TablesPage.razor` | Waiter · bottom nav Tables | My Tables / All Tables scope, list ↔ floor map, 250 ms debounce (`:399-404`) |
| `/tables/{id}`, `/orders/{id}` | `Pages/Waiter/TableDetailsPage.razor` | Waiter · back button | actions sheet, timeline, bill |
| `/tables/{t}/order[/{o}/add]`, `/orders/new`, `/orders/{o}/add` | `Pages/Waiter/OrderBuilderPage.razor` | Waiter · back button; New order sheet | sticky `CartBar`, review `BottomSheet`, drafts in `DraftStore` |
| `/my-orders` | `Pages/Waiter/MyOrdersPage.razor` | Waiter · bottom nav Orders | Held / active |
| `/kitchen` | `Pages/Kitchen/KitchenPage.razor` (+ `KitchenHeader`, `TicketCard`, `TicketDetailPane`) | Kitchen · headnav | 250 ms debounce (`:272-277`) |
| `/kitchen/completed` | `Pages/Kitchen/CompletedPage.razor` | Kitchen · headnav | refresh per event, no debounce (`:93`) |
| `/kitchen/station` | `Pages/Kitchen/StationPage.razor` | Kitchen · headnav | |
| `/kitchen/stock` | `Pages/Kitchen/StockPage.razor` | Kitchen · overflow menu (`KitchenHeader.razor:30`) | |
| `/settings` | `Pages/Settings.razor` | Kitchen headnav / waiter More sheet | |

Per role (default permission sets, `RolePermissionMap.cs`): Waiter → Waiter shell. Kitchen → Kitchen shell. Cashier, Manager, Admin → **Waiter shell** (they hold `tables.view`); no Android screen for billing, approvals, manager live view or a read-only kitchen monitor. All pages carry only `[Authorize]` (e.g. `KitchenPage.razor:2`), so the shell, not the route, decides what a role sees; the API is the enforcement point.

## 3. Issues

### AND-001 — No navigation rail on tablets; phone bottom bar stretched to 1280 px · P2
- Evidence: `MainLayout.razor:59-67` always renders `.bottomnav` in waiter mode; `.bottomnav` rules have no width breakpoint (`app.css:47-52, 393-397`).
- Reproduction: 800×1280 or 1280×800 waiter → five tabs each ~256 px wide at the bottom; content height reduced by 56 + safe area.
- Root cause: phone-first shell only; tablet adaptations limited to grids and the detail pane.
- Fix: `@media (min-width: 840px)` turn `.shell.waiter` into a 2-column grid: `.bottomnav` → 80 px left rail (column flex, same NavLinks, labels under icons, `--sidebar` tokens for navy); topbar spans the content column. No markup change needed beyond a wrapper class.
- Verification: Playwright/headless layout audit (existing Phase 6 harness, 11 viewports) asserting `.bottomnav` `getBoundingClientRect().width ≤ 96` at ≥ 840 px and bottom-anchored < 840.

### AND-002 — Order builder is single-column on tablets (menu above sticky cart; review in a sheet) · P2
- Evidence: `OrderBuilderPage.razor:140-152` items grid then `CartBar`; review only in `BottomSheet` (`:156-210`); the only ≥ 900 px rule widens item cards (`app.css:215-217`); `.cart` is `position: sticky; bottom: 0` (`app.css:199-200`).
- Reproduction: 1280×800 → menu grid full width, cart as a bottom strip; every review needs a modal sheet.
- Fix: ≥ 900 px wrap items + cart in `grid-template-columns: 1fr 360px`; render the review content (lines, notes, Send) in the right column (reuse the sheet's inner markup as a component); keep the sheet < 900.
- Verification: layout audit at 1024×768 and 1280×800: cart column visible with Send button inside viewport without opening a sheet.

### AND-003 — Kitchen top bar overflows at 320 px (and at 360 px while reconnecting); waiter bar overflows at 320 px while reconnecting · P2
- Evidence: phone rules hide brand/clock/theme but keep four headnav links at `min-width: 40px` (`kitchen.css:83-88`), bell and avatar are `.btn.icon` `min-width: 48px` (`app.css:88`), title `min-width: 48px` (`app.css:446`), gaps 2 px; `.shell { overflow: hidden }` (`app.css:35`). Sum ≈ 16 pad + 48 + 166 + 17 (connected dot) + 48 + 48 + 10 ≈ 353 px; with the "Reconnecting…" pill (~105 px) ≈ 441 px. Waiter at 320: 20 + 48 back + 48 title + 105 pill + 48 + 48 + 24 ≈ 341 px.
- Reproduction: kitchen account on a 320×568 phone → avatar/sign-out clipped off the right edge; any phone at 360 during reconnect.
- Fix: < 400 px move Completed/Station/Settings into the existing kitchen overflow menu (`KitchenHeader.razor` menu) leaving one Kitchen link; pill shows dot only (text visually hidden) for all states under 420 px, with the state word in `aria-label` and the full text in `OfflineBanner`.
- Verification: layout audit at 320×568 and 360×640 in Connected / Reconnecting / Offline states: `scrollWidth ≤ clientWidth` for `.topbar` and avatar rect inside viewport.

### AND-004 — Keyboard (IME) insets ignored under edge-to-edge · P2 · UNCONFIRMED on device
- Evidence: `MainActivity.cs:153` requests `SystemBars() | DisplayCutout()` only and returns `WindowInsetsCompat.Consumed` (`:158`); edge-to-edge is in force (`:68-70`); no `WindowSoftInputMode` set; relies on `interactive-widget=resizes-content` (`index.html:6`).
- Reproduction (expected): Android 15 phone, Order builder → review sheet → tap "Order notes" textarea → keyboard covers Send / Place order and the lower textarea; same on sign-in password at 320×568.
- Fix: include `WindowInsetsCompat.Type.Ime()`; bottom padding = `max(systemBars.bottom, ime.bottom)`; do not return `Consumed` for IME so the WebView resizes; add `scrollIntoView({block:'nearest'})` on focus for sheet inputs.
- Verification: device test on API 35 emulator: focused input and primary button rects above the IME top (`window.visualViewport.height`).

### AND-005 — Font scaling and zoom: px-only type and pinch zoom disabled · P3 · UNCONFIRMED
- Evidence: all type tokens in px (`tokens.css:74-86`); `maximum-scale=1.0` (`index.html:6`); no `WebSettings.TextZoom` handling (`MainPage.xaml.cs:10-13`).
- Risk: if the WebView does not follow the system font scale, low-vision staff cannot enlarge text; if it does (TextZoom), fixed-height rows (`min-height: 56px` tabs, `.btn.icon` 48) and the AND-003 bars overflow sooner.
- Fix: set `TextZoom = (int)(Resources.Configuration.FontScale * 100)` capped at 130; audit at 130 %; allow pinch zoom on non-POS pages.
- Verification: emulator at font scale 1.3: layout audit repeated, no horizontal overflow.

### AND-006 — Role/multi-role coverage of the Android shell · P3
- Evidence: `ShellMode.cs:22` Kitchen wins whenever the Kitchen role is present → a Waiter+Kitchen user gets no waiter nav; Cashier/Manager/Admin get the waiter shell (`:27`); More sheet shows only the first role (`MainLayout.razor:83`); routes are `[Authorize]` only, so deep links (`/kitchen` from a waiter) render then fail with API 403.
- Fix: mode switcher in More when both permissions are present; show all roles; route guards from server capabilities (see 05 doc) rendering a "not available for your role" state instead of a failing page.
- Verification: bUnit `MainLayoutTests.WaiterKitchenUser_SeesModeSwitch`; `Routes` test for `/kitchen` as waiter → friendly state, no API call.

### AND-007 — Hardware Back ignores open sheets · P3
- Evidence: `MainActivity.cs:111-120` only checks `WebView.CanGoBack()`; sheets are component state (`MainLayout.razor:69-108`, `OrderBuilderPage.razor:156`).
- Reproduction: open the review sheet → Back → page navigates away instead of closing the sheet (cart survives via `DraftStore`, so no data loss).
- Fix: JS `history.pushState` when a `BottomSheet` opens and `popstate` closes it; or a `IBackHandler` stack in `ShellState` consulted before WebView history.
- Verification: bUnit + device check: Back with sheet open closes the sheet, URL unchanged.

### AND-008 — Reduced-motion coverage partial · P3
- Evidence: `.page { scroll-behavior: smooth }` (`app.css:46`) and pressed `transform: scale(0.98)` (`app.css:482-484`) are not disabled under `prefers-reduced-motion` (only transitions/animations are, `app.css:127, 269, 478-481`).
- Fix: add `scroll-behavior: auto; transform: none` inside the reduced-motion block.
- Verification: CSS contract test (string check) in `WebTokenContractTests`.

## 4. What is already right (verified)
Safe-area top/bottom handled natively (`MainActivity.cs:146-158`) and in CSS (`--safe-bottom`, `app.css:48,125`); bottom sheets cap at `100dvh-24px` and centre ≥ 720 (`app.css:124-134`); detail pane pinned right ≥ 1024 (`app.css:355-360`); rotation does not reload (ConfigChanges); cart persisted on every change (`OrderBuilderPage.razor:726-734`) to `Preferences` (`MauiHostServices.cs:38-65`), so back/rotation/suspend/kill keep lines; status chips always icon + label (`Shared/StatusBadge.razor:1`); focus rings via `--focus-ring` (`app.css:487-490`).

## 5. Proposed design (reuse tokens/components)
- Breakpoints: **< 600 phone** (top app bar 52 + bottom nav 56), **600–839 large phone/small tablet portrait** (same, two-column grids), **≥ 840 tablet** (80 px navy rail using `--sidebar*` tokens + content), **≥ 1024** master–detail (existing `DetailPane`) and builder menu|cart split.
- Top app bar: back or brand, title (1 line) + subtitle, pill (dot < 420), bell, avatar; everything else in More / overflow.
- Kitchen tablet: ticket titles `--fs-20`, items `--fs-18`, action buttons ≥ 56 px at ≥ 1024 (extend `kitchen.css:34`); headnav labels ≥ 1100 (existing).
- Bottom sheets for pickers/review on phones; inline panels on tablets.
- IME-aware insets (AND-004) + sticky primary action above keyboard.
- Same status tokens as desktop (21 doc UIX-012).
