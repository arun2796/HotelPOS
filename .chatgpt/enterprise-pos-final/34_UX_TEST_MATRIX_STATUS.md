# 34 - UX test matrix status (UX10 Windows, UX11 Android)

> **RECONCILED 2026-12-04:** this grid is still the authoritative cell status for UX10/UX11 (11 of 35 Windows cells automated; no automated Android viewport). Added since it was written: Phase 20 Windows screenshots (35 PNG, about 18 looked at, 7 defects fixed: `evidence/p20-visual-notes.md`) and one Android emulator spot-check (`evidence/p21-android-notes.md`, 4 viewports, builder path only). Device-by-device view: `15_DEVICE_COMPATIBILITY_MATRIX.md`. **Final verification (2026-12-04) is merged below and in 15:** Windows in a real off-screen Window (`fpg-uiwin-notes.md`, `evidence/screens-final-win/`) and Android on one emulator (`fpg-uiandroid-notes.md`, `evidence/screens-final-android/`). Neither is a real monitor or a real device.

Phase 20, 2026-12-03. Source of the matrices: 04_BUSINESS_REQUIREMENTS_MATRIX.md lines UX10 and UX11. Status words, used honestly:

- **Automated-pass** - an automated test in the repository exercises this row and passed in the Phase 20 full run.
- **Not run** - nothing was executed for this row. Not "passed", not "assumed fine".
- **Needs device** - can only be judged on a real Windows machine at that DPI/scale, or on a real device/emulator. No such check was done in this effort.

"Automated-pass" for a layout row means: the screen was loaded in a WPF test host at that size and the assertions in `ScreenRenderingTests` / `ShellLayoutTests` held (no load exception, no zero-size controls, key elements inside the viewport). It is not an eye-check.

## UX10 - Windows desktop (HotelPOS.Desktop)

The automated check is `ScreenRenderingTests.KeyScreens_RenderAtSupportedResolutionsAndDpi_WithoutBindingErrors` (a Theory over logical size + render DPI, Desktop project). For each combination it renders the key screens (more than 100 audited screens/states in total) and asserts: no WPF binding error, and no control pushed outside the window (`LayoutAudit`). The combinations map to physical resolution / Windows scale as follows (logical DIP size = physical / scale):

| Resolution | 100 % | 125 % | 150 % | 175 % | 200 % |
|---|---|---|---|---|---|
| 1024x768 | Automated-pass | Not run (819x614 DIP, listed in the 21 audit as a risk) | Not run | Not run | Not run |
| 1280x720 | Automated-pass | Not run | Not run | Not run | Not run |
| 1366x768 | Automated-pass | Automated-pass | Not run | Not run | Not run |
| 1600x900 | Not run | Not run | Not run | Not run | Not run |
| 1920x1080 | Automated-pass | Automated-pass | Automated-pass | Checked (FinalWin harness, 1097x617 DIP @168 dpi, opt-in test + PNGs) | Checked (FinalWin harness, 960x600 DIP @192 dpi) |
| 2560x1440 | Automated-pass | Not run | Automated-pass | Not run | Not run |
| 3840x2160 | Automated-pass | Not run | Not run | Not run | Automated-pass |

The 125 % column for 1920x1080 is rendered as 1536x864 DIP @120 dpi, 150 % as 1280x720 @144, 2560x1440 @150 as 1707x960 @144, 3840x2160 @200 as 1920x1080 @192 (WPF renders at the nearest standard DPI step, so 125 % is 120 dpi and 150 % is 144 dpi; 175 % would be 168 dpi and is not in the test). Two further legacy rows (1366x768 DIP @120, 1920x1080 DIP @144) do not correspond to a matrix cell. Shell fit (`ShellLayoutTests`) and the cashier three-pane layout (`CashierWorkspaceLayoutTests`) add fixed-size checks, and Phase 14 recorded eye-check sizes of 960x600@200, 1024x768@125, 1366x768@125, 1920x1080@200 as unseen. Only light theme is covered by the Phase 20 run of the Theory; dark and high-contrast layout were not asserted separately.
| Other UX10 item | Status |
|---|---|
| Resize behaviour (shrink to MinWidth 1024 / MinHeight 680 and back) | Not run (only fixed-size renders) |
| Maximized (window larger than work area, taskbar overlap) | Needs device - the 21 audit predicted the status bar and page bottoms fall under the taskbar; the fix is covered only by a fixed-size render test |
| Touch (targets, scrolling, on-screen keyboard) | Needs device |
| Logical-DPI-aware sizing (DIP based, no pixel constants) | Automated-pass for the three sizes above; not checked at other scales |
| Eye-check screenshots | Phase 20: about 18 PNGs; final verification: about 14 more looked at, the rest covered by an empty layout audit (`fpg-uiwin-notes.md`). 10 defects found (D1-D5 fixed, D6-D10 open, see 15) |
| Real off-screen Window checks (FinalWin, opt-in tests, 8 pass) | Rail tooltips, drawer overlay below 1200 DIP, keyboard focus walk (57 stops, primary actions reached), touch-target report, cashier Finalize / Void / Complete payment inside the window at 960x600, 1024x768, 1093x614, 1366x768, 1920x1080 |

## UX11 - Android (HotelPOS.Android + shared Razor client)

Update 2026-12-04: one emulator (API 34) was driven through the rows marked Checked (emulator) in 15 (`fpg-uiandroid-notes.md`); no physical device exists. The original text follows: no emulator or device run existed for any row. The shared Razor components are covered by bUnit component tests (Client project, 480 passing in Phase 19) which render markup but have **no viewport, CSS layout or real WebView**. The Phase 6 Playwright layout harness lives outside the repository and was not re-run in Phase 20. The plan's evidence ("layout audit across the 9 viewports + 3 emulator screenshots") has therefore not been produced.

| Viewport | Class | Portrait | Landscape | Large font scale | Keyboard visible |
|---|---|---|---|---|---|
| 320x568 | small phone | Not run | Not run | Needs device | Needs device |
| 360x640 | phone | Checked (emulator) | Not run | Needs device | Needs device |
| 375x812 | large phone | Not run | Not run | Needs device | Needs device |
| 393x852 | large phone | Checked (emulator) | Checked at 852x393 | Checked (emulator, 1.3x) | Checked (emulator; Send hidden behind the keyboard in the review sheet, open) |
| 412x915 | large phone | Checked (emulator) | Not run | Needs device | Needs device |
| 600x960 | 7-inch tablet | Checked (emulator, kitchen top bar fixed) | Not run | Needs device | Needs device |
| 800x1280 | 10-inch tablet | Checked (emulator) | Not run | Needs device | Needs device |
| 960x600 | tablet landscape | - | Not run | Needs device | Needs device |
| 1280x800 | 12-inch tablet landscape | - | Checked (emulator, chair picker compacted) | Checked once (dark + 1.3x) | Needs device |

| Other UX11 item | Status |
|---|---|
| Breakpoint logic (<600 phone bottom nav, 600-1023 rail, >=1024 two-pane builder) | Automated-pass only at the C# level (`ViewportState` flags, component markup in bUnit); CSS grid behaviour Not run |
| No clipped text / overlaps / horizontal overflow | Checked at 7 emulator viewports by eye (screenshots read at reduced size); no automated audit |
| Primary buttons reachable, footer not over content | Not run |
| Sidebar/rail mismatch, nav after resize or rotation | Not run |
| IME / keyboard insets (AND-004) | Checked (emulator API 34); real IMEs Needs device |
| Font scale 1.3 (AND-005 `TextZoom`) | Checked (emulator): no clipping |
| System insets / safe areas | Checked (emulator, gesture pill, 3 sizes + landscape); cutouts Needs device |
| Back button closes sheets (AND-007) | Found broken, fixed, Checked (emulator API 34); predictive back Needs device |
| Real Windows + Android screenshots | Windows: `screens-final-win` (render harness); Android: `screens-final-android` (emulator); real devices Needs device |

## What closes the gaps

1. Run the Phase 6 Playwright layout audit against the Razor client at the nine viewports (cheap, headless, covers the "Not run" CSS rows but not native insets).
2. One emulator (API 35) pass: phone 360x640 and 412x915, tablet 800x1280, keyboard + font scale 1.3 (covers the "Needs device" rows).
3. A Windows machine with real 125/150/175 % scale for the remaining UX10 cells, including maximize over a taskbar and touch.
