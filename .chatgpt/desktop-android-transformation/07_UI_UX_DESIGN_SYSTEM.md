# 07 UI/UX Design System (Phase 4) — inventory against the master prompt §8

Finding: a design system **already exists on both clients**; Phase 4 is a gap audit, not a rebuild. Sources: `src/HotelPOS.Desktop/Themes/{Tokens.Light,Tokens.Dark,DesignSystem,Controls,Cashier,Admin,Density.*}.xaml`, `src/HotelPOS.Client.Shared/wwwroot/css/{tokens,app,waiter,kitchen}.css`. Token parity between the two is enforced by `WebTokenContractTests` (Client.Tests).

| §8 requirement | Desktop (WPF) | Android / shared (Razor) | State |
|---|---|---|---|
| Light + dark themes | `Tokens.Light/Dark.xaml` | `:root` + `prefers-color-scheme` + `data-theme`, `ThemeToggle` | present |
| Semantic status colours | `Brush.Status.*`, `StatusBadge`, `Banner.*` | `--st-*`, `--success/warning/danger/info(-soft/-text)` (text variants chosen for contrast), `StatusBadge` | present |
| Typography / spacing | `DesignSystem.xaml` scales, `Density.Compact/Comfort` | `--fs-*`, `--sp-*`, Inter self-hosted (offline-safe) | present |
| Responsive cards / grids | `AdaptivePanel`, `Panes`, `KpiTile` | grid breakpoints 480/600/720/900/1024/1100/1280; `KpiTile`, `OrderCard`, `DetailPane` | present (device matrix verification = Phases 5/6) |
| Accessible touch targets | density styles | `--touch: 48px` on buttons, tabs, chips, inputs; toasts 44px | present |
| Keyboard shortcuts | `InputBindings` in ~all list/billing views | `:focus-visible` | present (desktop); N/A web-touch |
| Functional animation, reduced motion | `TransitioningContentControl` | `prefers-reduced-motion` guards on sheet, skeleton, switches | present |
| Focus indicators | `Focus.Visual`, `Brush.Focus` | `--focus-ring`, `:focus-visible` | present |
| Skeleton loading | `BusyOverlay` | `Skeleton.razor` (shimmer, reduced-motion safe) | present |
| Empty states | `EmptyState` control | `EmptyState.razor` | present |
| Error recovery | `Banner.Error` | `ErrorState.razor` (retry) | present |
| Offline / reconnecting | status bar + connection resilience | `OfflineBanner.razor`, `ConnectionPill.razor`, resync on reconnect (Phase 3) | present |
| Confirm destructive actions | `IDialogService.ConfirmAsync` | `BottomSheet` confirms for sign-out, release table, cancel order, cancel line | present (cart-line removal is an undoable draft edit — not confirmed by design) |
| Collapsible sidebar / multi-panel | `ShellView` (fixed 196px since Phase K, per owner's choice) | N/A | **owner-chosen fixed width; "collapsible" not offered — decision needed** |
| Mobile bottom nav / sheets | N/A | `.bottomnav`, `BottomSheet` | present |
| Tablet master-detail | N/A | `DetailPane`, kitchen board + `TicketDetailPane` | present |
| Kitchen distance legibility | `KitchenDisplay` view | `kitchen.css` | **gap fixed**: ticket timer was 13px → 20px bold tabular; ≥1600px displays get 36px table no., 28px timer, 24px lines, 56px buttons |

## Phase 4 changes
- `kitchen.css`: timer size, tabular numerals, large-display scale (IMPLEMENTED; Client.Tests token + kitchen subset 28/28 pass).
- **Not visually verified** — no screenshot/device run yet; confirm in the Phase 6 viewport pass (1280×800 tablet, 1600+ monitor).

## Remaining design-system gaps → later phases
1. Desktop 1024×768 / 4K / 125–200% matrix (only 1280×720@96, 1366×768@120, 1920×1080@144 are covered by `ScreenRenderingTests`) → Phase 5.
2. Android 360×640 … 800×1280 portrait/landscape layout checks, bottom-sheet vs full-screen dialogs → Phase 6.
3. Decision: collapsible desktop sidebar (prompt §8) vs the owner's fixed-width choice (Phase K).
