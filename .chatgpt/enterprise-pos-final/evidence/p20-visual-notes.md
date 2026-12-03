# Phase 20 - Desktop visual check (UX10 Windows matrix) - evidence notes

Branch `feature/p20-visual` (worktree `HotelPOS-p20-visual`, from d014c45). Desktop project only. No database, no API, no installer, no push.

## What was captured
- Harness: `ScreenRenderingTests.Phase20_CaptureScreens` (new file `tests/HotelPOS.Desktop.Tests/Rendering/ScreenRenderingTests.Phase20.cs`, `ScreenRenderingTests` made `partial`). Opt-in: runs only when `HOTELPOS_P20_CAPTURE=1`; `HOTELPOS_SCREENS_DIR` now overrides the PNG folder (default unchanged: `%TEMP%\hotelpos-screens`). It calls `ShellViewModel.ApplyWindowWidth(w)` so the sidebar is 232 or the 68 rail as in a real window, renders with `RenderTargetBitmap`, and writes the existing `LayoutAudit` findings (`p20-layout-findings.txt`, empty after the fixes) and truncated texts (`p20-truncated.txt`).
- 35 PNG in `evidence/screens-p20/`: login; admin dashboard (1366x768 sidebar 232, 1024x768 rail 68, 1093x614 @120 dpi = 1366x768@125, 960x600 @192 dpi = MinSize / 1920x1080@200; light and dark); table map; kitchen display; users (+editor 1366); menu items (1024, 960@200 dark); devices; printers (1024, 960@200, 1366 dark); day-end checks; reports; shifts; import; waiter home (1024, 960@200 dark); cashier queue, bill + payment (1366 wide, 1024 stacked, 1093@125 stacked, 960@200 stacked, light/dark), Refunds tab, Shift tab.
- Eyeballed (Read): about 18 of them (dashboard x3, cashier bill x4, users x3, printers 1024, devices x2, day-end, table map x2, kitchen 1366, refunds, menu 960 dark, reports dark, waiter dark). The rest were captured and are covered by the layout audit only (no clipped/outside-window control) - not looked at one by one.
- Existing suites: `ScreenRenderingTests` (92-screen run + the 13-size matrix with binding-error and layout audit), `CashierWorkspaceLayoutTests`, `LayoutAuditTests`, `Shell*` pass after the fixes (50 passed). `ThemeTokenContractTests`/`PrimitiveTests` pass (74) when the output folder is inside the repo; they fail only when OutDir is outside the repo (repo-scanning tests, known trap).

## Defects (screen, size, what, fixed)
| # | Screen | Size | Defect | Fixed |
|---|---|---|---|---|
| 1 | Dashboard, Active orders grid | 1366x768, sidebar 232 | TOTAL cell cut ("1,240.0(") - column 84 DIP | Y (100 DIP) |
| 2 | Cashier payment pane | 1366x768 sidebar 232; 1093x614@125 | Quick-tender amounts cut ("1,150.(") - five buttons in 340 DIP | Y (Viewbox, shrink only when needed; same AutomationProperties.Name) |
| 3 | Cashier bill header | 1366x768 sidebar 232 | Status badge cut under the close button in the 390 DIP bill pane | Y (title + badge in a WrapPanel) |
| 4 | Cashier workspace | 1024x768 (stacked), 1366x768 sidebar 232, 960x600@200 | Bill lines area collapsed to 0-30 DIP, Total half cut, Finalize / Reopen / Void / Split unreachable, queue list hidden under 4 rows of filter chips | Y, mitigated: workspace now sits in a `MinSizeScrollViewer` (min height 640 three-pane, 960 stacked; pay panel max 40 % when stacked) and scrolls below that. On 768 px the cashier scrolls a little instead of losing functions; the queue list is still short next to the chips (not redesigned) |
| 5 | Cashier bill actions | 1024 stacked | "Reopen for waiter" cut to "Reopen for wai" | Y (caption wraps) |
| 6 | Devices grid | 1024x768 | LIVE chip, VERSION header, ENROLMENT chip, MACHINE, LAST SEEN cut | Y (MinWidths); "OLD-COUNTER" still slightly cut, grid scrolls sideways |
| 7 | Table map floor-plan tiles | all, worst in dark | Tile labels used system black, not the tone text colour (unreadable on dark fills; light tiles lost their tone text too) | Y (`FloorTileButton` sets Foreground per status; the content inherits from the Button, not from the surface Border) |

## Not fixed / observations
- Users page with the editor open (the 1366 shot; a 1024 shot was dropped as misleading): the harness page never gets `SizeChanged`, so the overlay drawer (< 1200 DIP) does not engage; the editor stays a side column and the page header description wraps letter by letter (header 700 DIP tall). An attempted `EditorDrawer` change was based on this wrong reading and was reverted. Real overlay drawer behaviour (Users, Menu items at 960, other 14 pages) is NOT verified. The PageHeader description column collapsing when the toolbar is wide is a latent defect for any real window around 1200-1280.
- Table "Billing" tile is the bright lime `Brush.BillingFluor` while the legend chip for Bill requested is amber (deliberate token, not changed).
- Sidebar rail at 960x600: the footer (avatar + 3 actions) takes half the rail height; the nav list scrolls to about 8 items.
- Sidebar footer name "Arun (Waiter)" truncated in the 232 sidebar (long fake name, informational).
- Bill line item name empty in the cashier render ("2 x" only): looks like fake data (`DisplayName` unset); not confirmed in the real app.
- Day-end summary / done steps not captured (Continue stays disabled until an override is typed; Modules/DayEnd is being edited by the regression agent). Import wizard step 2/3, Refunds list contents, KDS stock counts, print preview, modals: not re-captured here (Phase 19 harness covers their rendering at 1366x800).
- Not checkable here: touch input and hit-target feel, a real monitor at 125/150/200 % (renders only simulate DPI with `RenderTargetBitmap`), window chrome (render host has no 30 DIP title bar, so real viewports are 30 DIP shorter), 2560x1440 and 3840x2160 screens (matrix test covers binding/audit only, not eyeballed), animations, the real overlay drawer, per-monitor DPI change while running.

## Android
Not exercised. What exists on this PC: Android SDK at `C:\Android\android-sdk` (`ANDROID_HOME` set; platform-tools/adb.exe, emulator, cmdline-tools, system-images present), AVDs `hotelpos_e2e` and `solar_test` under `%USERPROFILE%\.android\avd`. Built APKs exist only in the main checkout `Restaurant_Pos\artifacts\android` (0.1.0 test, 0.1.1, 0.1.2 built 2026-12-01), all older than the Phase 15/16 Android work on this branch, so they would not show the current UI. `adb`/`emulator` are not on PATH. No emulator was started, no APK or installer built. Android visual check: not done here; needs a fresh APK from this branch.

## Files changed
`Themes/Cashier.xaml`, `Themes/DesignSystem.xaml`, `Modules/Billing/CashierWorkspaceView.xaml(.cs)`, `Modules/Dashboard/DashboardView.xaml`, `Modules/Admin/DevicesView.xaml`, `tests/.../Rendering/ScreenRenderingTests.cs` (partial + output-dir env var), `ScreenRenderingTests.Phase20.cs` (new), `evidence/screens-p20/`.
