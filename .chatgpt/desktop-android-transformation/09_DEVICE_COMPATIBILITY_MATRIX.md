# 09 Screen & Device Compatibility Matrix

Legend: **AUTO** = automated test ran green on this PC (WPF layout rendered off-screen at the stated logical size and DPI; no physical monitor, touchscreen or device involved). **PENDING** = not run. Nothing is MANUALLY or UAT verified.

## Windows desktop (Phase 5) — `ScreenRenderingTests.KeyScreens_RenderAtSupportedResolutionsAndDpi_WithoutBindingErrors`
Screens per size: Admin dashboard, Tables, My Tables, Order Overview (+dark), Orders, Kitchen Display (+dark), Shifts (+dark), Cashier Billing (+dark). Checks: no binding errors, **no visible control outside the window** (`LayoutAudit`, proven by a negative-control test and a ≥100-controls coverage guard), truncated-text report written to the test output folder.

| Physical resolution / Windows scale | Rendered as (logical, DPI) | Result |
|---|---|---|
| 1024×768 / 100 % | 1024×768 @96 | AUTO pass (after fixes below) |
| 1280×720 / 100 % | 1280×720 @96 | AUTO pass |
| 1366×768 / 100 % | 1366×768 @96 | AUTO pass |
| 1366×768 / 125 % | 1093×614 @120 | AUTO pass |
| 1920×1080 / 100 % | 1920×1080 @96 | AUTO pass |
| 1920×1080 / 125 % | 1536×864 @120 | AUTO pass |
| 1920×1080 / 150 % | 1280×720 @144 | AUTO pass |
| 2560×1440 / 100 % | 2560×1440 @96 | AUTO pass |
| 2560×1440 / 150 % | 1707×960 @144 | AUTO pass |
| 3840×2160 / 100 % | 3840×2160 @96 | AUTO pass |
| 3840×2160 / 200 % | 1920×1080 @192 | AUTO pass |
| older points kept | 1366×768 @120, 1920×1080 @144 | AUTO pass |

Window resizing and 175 %/DPI changes while the app runs: **PENDING** (render harness is static). Touchscreen input and a physical large kitchen monitor: **PENDING / BLOCKED (no hardware)**.

### Defects found by the audit and fixed (Phase 5)
| # | Where | Defect at 1024×768 | Fix |
|---|---|---|---|
| L-1 | `TableMapView.xaml` Order Overview rows | Fixed column widths (~785 px) pushed the **Open / expand buttons off the right edge** of a ScrollViewer with horizontal scrolling disabled → unreachable | star columns with MinWidths; money breakdown on a second line |
| L-2 | `CashierWorkspaceView` (Billing) | three panes needed ≥1072 px; the Payment pane started at x=961 and ended at 1267 (**off-screen**) | tiers Wide/Narrow/Medium/Compact (queue/bill/pay 400/420/340, 340/360/340, 280/300/300, 240/250/262 with 8 px gaps); also fixed a 12 px off-by-one at 1180–1191 px; `CashierWorkspaceLayoutTests` proves each tier's panes fit |
| L-3 | Shell top bar | search fixed at 240 px squeezed the page title/subtitle | search 140 px below 1280 px (`ShellViewModel.SearchWidthFor`, tested) |
| L-4 | Sidebar brand | restaurant name 8 px too wide and cut | 11 px + tooltip |

### Known remaining (informational, from the truncation report)
- ≤1280 px: page subtitles trim with an ellipsis (tooltip shows full text) — by design; the in-harness measurement does not run `ApplyWindowWidth`, so the L-3 gain is **not measured**, only unit-tested.
- 1024 px: waiter name in a dashboard/orders grid cell is trimmed to 42–72 px (tooltip on hover).
- ≥1920 px: no truncated text reported.


## Android / shared UI (Phase 6) — `tools/layout-audit/audit.mjs`, headless Chromium
How: bUnit renders 8 real pages with data (`LayoutExport_*` tests, `HOTELPOS_MARKUP_EXPORT=<dir>`): Sign-in, Waiter Home, Tables, Order Builder, Table Details, My Orders, Kitchen board, Kitchen ticket detail. The auditor loads each with the **real** `tokens/app/waiter/kitchen.css` at 6 required viewports + their landscape rotations (11 in all), in light and dark = 176 runs, and reports sideways page scroll, elements outside the viewport, clipped text and touch targets under 44 px. Its detectors are proven by a negative control (a 900 px element, 20 px button and 30 px link were all reported).

| Viewport (CSS px) | Orientation | Light | Dark | Result |
|---|---|---|---|---|
| 360×640, 393×852, 412×915 | portrait + landscape (640×360, 852×393, 915×412) | yes | yes | AUTO pass (after fixes) |
| 600×960 | portrait + landscape (960×600) | yes | yes | AUTO pass |
| 800×1280 | portrait + landscape (1280×800) | yes | yes | AUTO pass (after fixes) |
| 1280×800 | landscape | yes | yes | AUTO pass |

Defects found by the audit and fixed:
| # | Where | Viewport | Defect | Fix |
|---|---|---|---|---|
| A-1 | Table Details → Kitchen tickets row | 360×640 | "Print KOT" pushed ~22 px off-screen | `.row.wrap`, both rows may wrap |
| A-2 | Kitchen board ticket chip | 800×1280 | **my Phase 4 20 px timer** overflowed the column (regression) | 18 px, 20 px ≥1024 px; chip may shrink/wrap; `.ticket-top` wraps; `.kds` columns `minmax(0,1fr)` |
| A-3 | Kitchen KPI strip | 800×1280 | 5th tile 4 px past the edge | `min-width:0` on the tile body; smaller tile padding/icon at 720–899 px |

Limits (not claimed): page content only — `MainLayout` chrome (top bar, bottom navigation, bottom sheets and dialogs) is not in the snapshots; no real Android WebView, font rendering, on-screen keyboard, safe areas or physical device; hover/active states and long-text/real data volumes not exercised; light/dark are the CSS token sets, not OS switching. 0 touch-target findings means every rendered control is ≥44 px, not that a finger was tried.
