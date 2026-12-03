# Phase 13 - Shared design system (UIX-006, UIX-012, AND-008, UX9) - evidence notes

Mode: code only (Owner directive 2026-12-03). No tests written or run. Whole solution builds (see Build). No EF migration. Branch `feature/p13` (worktree `HotelPOS-p13`, from d36be2f).

## Commits
- 2fa98c1 feat(contracts): StatusState + StatusStates mapping; pie and sparkles icons
- 785c9a5 feat(design): shared tokens (Tokens.xaml / tokens.css), 12 state brushes, focus fallback, reduced motion, ThemeService swap predicate
- c414a6a feat(web): StatusChip component; StatusBadge delegates to it
- 1722e45 feat(desktop): StatusChip control + column, MotionPolicy, nav accent bar + inset focus ring, chips on dashboard / active orders / table map
- (this notes file is committed last)

## IDs now "Coded (untested)"
- UIX-012 (status tokens: all 12 states + soft/text, light and dark). Caveat: Available = Ready and Occupied = Ordering still share a hue (see Ruling 2); they are told apart by solid vs soft fill, icon and label.
- UIX-006 (nav item: 3 DIP accent bar on the selected item, inset 2 DIP keyboard focus ring, no overlapping shared ring; web global `:focus-visible` fallback).
- AND-008 (web: `prefers-reduced-motion` stops all animation/transition/smooth scroll/press-scale; desktop: `MotionPolicy` on the Windows animation setting).
- UX9 (shared design system: single token vocabulary on both clients, StatusChip on both clients).

## What was built
Single token source
- NEW `src/HotelPOS.Desktop/Themes/Tokens.xaml` (theme-independent): spacing `sp-1..sp-6` (4/8/12/16/24/32) + `sp-N-pad` Thickness helpers, radii, type ramp `fs-12..fs-32`, named roles, `lh-body`, `touch`, focus ring width/offset, motion durations. Merged once in App.xaml before `Tokens.Light.xaml`.
- `src/HotelPOS.Client.Shared/wwwroot/css/tokens.css`: same names and numbers (key = custom property name without `--`). Added `--radius-chip`, `--radius-pill`, `--focus-ring-width/offset`, `--motion-fast/base` (the only names that were missing on the web side).
- Colours stay in `Tokens.Light.xaml` / `Tokens.Dark.xaml` (swapped by ThemeService) and tokens.css (`:root`, dark media block, `data-theme="dark"` block, the two dark blocks still identical). Old keys (`Radius.*`, `Font.Size.*`, `Size.*`, `--fs-title`, ...) are untouched and keep the same values, so nothing was renamed.

Twelve state tokens (names)
| State | Desktop accent / soft / text | Web accent / soft / text |
|---|---|---|
| Available | `Brush.Status.Available` / `Brush.StatusSoft.Available` / `Brush.StatusText.Available` | `--st-available` / `-soft` / `-text` |
| Occupied | `...Occupied` | `--st-occupied` |
| Reserved (new) | `...Reserved` | `--st-reserved` |
| Preparing | `...Preparing` | `--st-preparing` |
| Ready | `...Ready` | `--st-ready` |
| Payment pending (new) | `...PaymentPending` | `--st-payment-pending` |
| Partially paid (new) | `...PartiallyPaid` | `--st-partially-paid` |
| Completed (new) | `...Completed` | `--st-completed` |
| Cleaning (new) | `...Cleaning` | `--st-cleaning` |
| Out of service | `...OutOfService` | `--st-out` (older name kept) |
| Offline (new) | `...Offline` | `--st-offline` |
| Error (new) | `...Error` | `--st-error` |
Accents: Available/Ready #15803D, Occupied #2563EB, Reserved #7C3AED, Preparing #B45309, Payment pending #F59E0B, Partially paid #0D9488, Completed #4F46E5, Cleaning #0891B2, Out of service #94A3B8, Offline #64748B, Error #DC2626 (same in both themes, like the existing `Brush.Status.*`). Soft/text per theme; text on soft measured >= 4.5:1 (light 4.57-8.4, dark 6.3-9.2). Pre-existing keys `Brush.Status.Ordering/Billing` and `--st-ordering/--st-billing` remain.
Naming rule: desktop `Brush.Status.<State>` = web `--st-<slug>`; `Brush.StatusSoft/StatusText.<State>` = `--st-<slug>-soft/-text`. The soft/text brushes use the prefix `Brush.StatusSoft.` / `Brush.StatusText.` (not `Brush.Status.`) on purpose, because `ThemeTokenContractTests.TableAndTicketStatusColours_AreTheSameInBothThemes` requires every `Brush.Status.*` key to be identical in both themes.

StatusChip
- Contracts: NEW `Presentation/StatusState.cs`: `StatusState` enum (the 12), `StatusStates` (default display per state, css slug, `Of(...)` for TableStatus/ChairStatus/OrderStatus/KitchenOrderStatus/PaymentStatus/BillStatus/ReservationStatus, `For(ChairStatus)` wording, `Resolve(object)`, `Of(StatusDisplay)` reverse lookup built from all enums; a display claimed by two states or by a state-less status gives null). `StatusPresentation` is untouched except two icons: PartiallyPaid `clock` -> `pie`, TableStatus.Cleaning `clock` -> `sparkles` (both icons added to `Icon.razor` and `Icons.xaml`).
- Web: NEW `Shared/StatusChip.razor` (params `Status` | `Display` | `State`), NEW `wwwroot/css/status-chip.css` (linked in `HotelPOS.Android/wwwroot/index.html` after app.css). It emits the same markup as the old badge (`status-badge`, `data-testid="status-badge"`, tone and fill classes) plus `status-chip st-<slug>` and `data-state`.
- Desktop: NEW `Controls/StatusChip.cs` (`StatusChip : StatusBadge`, props `Status`, `State`, plus `Display`; `StatusChipColumn` for DataGrids), NEW `Themes/StatusChip.xaml` (style based on the StatusBadge template), `StatusBadge` unsealed with `Refresh`/`OnDisplayChanged` made protected virtual (no behaviour change).

Focus (UIX-006)
- Desktop `NavItem` (DesignSystem.xaml): `FocusVisualStyle` off (the shared ring has Margin -3 and overlapped neighbours 2 DIP away); added `Accent` (3 DIP, `Brush.SidebarAccent`, visible when selected) and `FocusRing` (2 DIP `Brush.Focus` border inside the item, visible on `IsKeyboardFocusWithin`).
- Web: `tokens.css` zero-specificity `:where(a[href], button, input, select, textarea, summary, [tabindex]):focus-visible` outline using `--focus`, `--focus-ring-width/offset`; component rules in app.css still win.

Reduced motion (AND-008)
- Web: `tokens.css` `@media (prefers-reduced-motion: reduce)`: animation/transition durations ~0, `scroll-behavior: auto` (covers `.page { scroll-behavior: smooth }`), `:active { transform: none }`, motion tokens 0ms. Done in tokens.css (not inside app.css's own block) so app.css is not touched.
- Desktop: NEW `Services/Ui/MotionPolicy.cs` (`AnimationsAllowed` = Windows "Animation effects" on and hardware rendering; `DurationFor`). `TransitioningContentControl.AnimationsAllowed` now delegates to it (value unchanged). The only code-driven animation in the app is that page transition; popups follow the Windows setting on their own.

ThemeService (needed by Tokens.xaml)
- `ThemeService.Swap` located the dictionary to replace by the substring `Themes/Tokens.`, which would also match the new `Themes/Tokens.xaml` and replace it with the theme file. It now takes a predicate (`Tokens.Light.xaml`/`Tokens.Dark.xaml`; `Themes/Density.`). Behaviour for the old dictionaries is identical.

## Where StatusChip is adopted
Web (all via `StatusBadge.razor`, which is now a one-line wrapper around `StatusChip`, so no page was edited): Kitchen (KitchenPage picked chip, TicketDetailPane status + delayed + order type, CompletedPage), Waiter HomePage (table order status, group status), MyOrdersPage, OrderBuilderPage (batch status), TableDetailsPage (order status, table status), TablesPage, OrderCard, TableCard, SignIn (server). Statuses with a semantic state take the new colours; others (Draft, Sent to kitchen, Served, Cancelled, order type, delayed, connection displays) keep their tone colours through the same component.
Desktop (`controls:StatusBadge` -> `controls:StatusChip`, `StatusBadgeColumn` -> `StatusChipColumn`): DashboardView (6 places: orders column, 4 chips, tables column), ActiveOrdersView (status column), TableMapView (orders column, table status chip, order chip, kitchen chip).

## Where it is NOT adopted yet (and why)
- Desktop connection pills (Dashboard line 45, ShellView status bar): Offline/Connecting use the danger/warning tone on purpose (alert); Phase 14 top-bar rework owns them.
- Desktop admin/cash lists with per-view `StatusBadge` style triggers (Backup, Devices, Users, Shifts, Expenses): their states (Running/Succeeded, Locked, Open/Closed, Active) are not among the 12; they keep tone badges.
- Desktop `TableTile`/`FloorTile` fills and the table-map legend dots still use the `Brush.Status.*` brushes directly (same colours; no chip there). Chair nodes on web (`ChairPicker.razor` `chair-*` classes, `FloorMap.razor`, waiter.css `.table-card` pastel tones) keep their own CSS classes. Phases 14/15 own those layouts.
- Billing queue, Reservations, Order list view models expose `StatusDisplay` but their XAML does not use a badge today (text only); to be converted when Phase 14 reworks the grids.
- Kitchen ticket header chips driven by css classes (`.kds-*`), Order timeline steps (`OrderTimeline.razor`) - tone variables only.

## Rulings
1. Ruling: new theme-dependent brushes live under `Brush.StatusSoft.<State>` / `Brush.StatusText.<State>` - because the existing Desktop contract test demands every `Brush.Status.*` be identical in both themes - cost if wrong: rename the prefix (mechanical, 24 keys).
2. Ruling: keep Available = Ready (#15803D) and Occupied = Ordering (#2563EB) hues; they differ by solid vs soft fill, icon and label - because `ThemeTokenContractTests.StatusColours_FollowTheTones` pins `Ready == Success`, `Available == Success`, `Ordering == Info`, and Phase 21 decision D8 chose that - cost if wrong: UIX-012's "two pairs indistinguishable" stays partly open; fix is one hue change in two token files plus that test.
3. Ruling: `StatusDisplay` and the existing `StatusPresentation` mapping are not extended with a state field - because tests compare `StatusDisplay` values by equality and the picture is cleaner as a separate mapping (`StatusStates`) - cost if wrong: a second lookup per chip (reverse map is built once).
4. Ruling: StatusBadge (web) becomes a wrapper around StatusChip, and the desktop chip is a StatusBadge subclass - because that adopts the chip on every screen with zero edits to screens that Phases 12/15/16-18 are changing - cost if wrong: StatusBadge colours change on all existing screens for statuses that have a state (intended), and any test that asserts exact tone colours of a state-mapped badge fails.
5. Ruling: order statuses Draft, Submitted, Accepted, Served, Cancelled and reservation statuses other than Booked have no semantic state (tone colours kept) - because none of the 12 states describes them truthfully - cost if wrong: add a mapping in `StatusStates.Of`.
6. Ruling: Offline chip uses slate (#64748B), Error uses red - because offline is a condition, error is a failure; the connection pills keep the red `StatusPresentation.Offline` tone badge - cost if wrong: change `--st-offline` / `Brush.Status.Offline`.
7. Ruling: the indeterminate ProgressBar runner and BusyOverlay fade keep animating under reduced motion - because they are activity feedback (not decoration), and editing their templates blind (code-only, no run) risks a runtime XAML failure - cost if wrong: Phase 19/20 adds a `MotionPolicy` trigger to the template.
8. Ruling: nav focus ring shows on `IsKeyboardFocusWithin` (also right after a mouse click, on the selected item) - because the plan prescribes that trigger and WPF has no keyboard-only property for a template trigger - cost if wrong: swap to a focus-visual adorner style.
9. Ruling: reduced-motion CSS and the focus fallback were added to tokens.css instead of app.css's existing block; chip css is a new file linked from Android index.html - because app.css and index.html are edited by Phases 15-18 - cost if wrong: move the rules (pure move).
10. Ruling: `Tokens.xaml` keys use the web names verbatim (`sp-3`, `fs-16`, `radius-card`); the old `Radius.*` / `Font.Size.*` keys stay defined where they were with equal values instead of becoming `StaticResource` aliases - because aliasing would edit DesignSystem.xaml/Density files that Phase 14 is rewriting - cost if wrong: a future value change must be made twice until the aliases are introduced.

## Tests expected to break / need updating (Phase 19)
- `WebTokenContractTests`: still passes as far as read (first `}` of each block is not inside a comment; I removed `{}` from comments for that reason). Extend it: new keys exist in both XAML and CSS, soft/text pairs, pairwise distance of the 12 accents (will fail for Available/Ready by ruling 2), hex-free Razor still holds.
- `ThemeTokenContractTests.LightAndDarkTokens_DefineTheSameKeys`: still holds (same keys added to both files). Add the new soft/text pairs to `ContrastPairs`.
- `PrimitivesTests` (Client, StatusBadge): StatusBadge now renders a nested `StatusChip`; class names and `data-testid="status-badge"` are unchanged, so it should pass; an exact-markup assertion would fail.
- `StatusPresentationTests`: icons for PartiallyPaid (`pie`) and Cleaning (`sparkles`) changed; `Icon.Paths` parity assertions pass (icons added). Add tests for `StatusStates` (every enum member resolves, reverse map has no collisions).
- Desktop render/UI tests that look for `StatusBadgeColumn` columns on Dashboard/ActiveOrders/TableMap (find by type): `StatusChipColumn` is a different type.
- Desktop tests calling `TransitioningContentControl.AnimationsAllowed`: unchanged value.
- New tests wanted: ThemeService swaps Tokens.Light/Dark without touching Tokens.xaml; StatusChip bUnit (state class, icon + label, solid Ready); WPF StatusChip colour per state in both themes.

## Gaps
- Not run: no unit, bUnit, render or device test; no screenshot of either theme; nav focus ring and chips are unseen.
- Chair/table tiles and web chair nodes still colour themselves; the legend is not generated from `StatusStates`.
- High-contrast / Windows forced-colours: only web has a `forced-colors` rule for the chip.
- Dark theme accents for Completed (2.6:1) and Offline (3.5:1) against the card surface are below 3:1 for the 6 px dot/hairline; the label text carries meaning (>= 6:1).
- Android: `window.matchMedia('(prefers-reduced-motion)')` follows the Android "Remove animations" setting in WebView only on recent WebView versions; not verified on a device.
- Per-screen layout/focus work, PageHeader, grid standards belong to Phase 14/15.

## Files edited in existing screens / shared files (merge-conflict candidates)
- `HotelPOS.Desktop/Themes/DesignSystem.xaml` (NavItem style only, ~12 lines) - Phase 14 sidebar rework conflicts here.
- `HotelPOS.Desktop/Modules/Dashboard/DashboardView.xaml` (7 one-word element renames), `Modules/Orders/ActiveOrdersView.xaml` (1), `Modules/Tables/TableMapView.xaml` (4) - Phases 14/16/17/18 touch these views.
- `HotelPOS.Desktop/App.xaml` (2 merged dictionaries), `Themes/Tokens.Light.xaml`, `Themes/Tokens.Dark.xaml` (added brushes after `Brush.Status.OutOfService`), `Resources/Icons.xaml` (2 icons appended), `Services/Ui/ThemeService.cs`, `Controls/StatusBadge.cs` (unsealed/virtual), `Controls/TransitioningContentControl.cs` (1 line).
- `HotelPOS.Client.Shared/Shared/StatusBadge.razor` (body replaced), `Shared/Icon.razor` (2 paths), `wwwroot/css/tokens.css`, `HotelPOS.Android/wwwroot/index.html` (1 link).
- `HotelPOS.Contracts/Presentation/StatusPresentation.cs` (2 icon names).
- New files: `Contracts/Presentation/StatusState.cs`, `Desktop/Themes/Tokens.xaml`, `Desktop/Themes/StatusChip.xaml`, `Desktop/Controls/StatusChip.cs`, `Desktop/Services/Ui/MotionPolicy.cs`, `Client.Shared/Shared/StatusChip.razor`, `Client.Shared/wwwroot/css/status-chip.css`.

## Build
`dotnet build Restaurant_Pos/HotelPOS.sln`: 0 errors (2 pre-existing-style warnings). First attempt failed on XML comments containing two hyphens in the new XAML files (MC3000); fixed. Desktop `obj/Debug` was deleted before the rebuild (BG1002 glitch). The app was not started, so XAML runtime resolution (StatusChip style BasedOn StatusBadge, NavItem triggers) is verified by compile only.
