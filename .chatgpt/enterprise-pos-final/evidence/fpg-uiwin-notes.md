# FPG-UIWIN - final Windows UI/UX verification (section 9) - notes

Branch `fpg/uiwin` (worktree `HotelPOS-fpg-uiwin`, from 221e23b). Desktop project and its tests only. No push, no merge, no database, no API, no installer. Touchscreen and a real monitor at 125/150/175/200 % were NOT physically tried; DPI is simulated by `RenderTargetBitmap` at the target DPI.

## Harness change (what was unverifiable before is verifiable now)
`tests/HotelPOS.Desktop.Tests/Rendering/ScreenRenderingTests.FinalWin.cs` hosts the screen in a REAL off-screen `Window` (WindowStyle None, Left -20000), so `Loaded` and `SizeChanged` fire as in the shipped app. The shell reads the window width itself (232 expanded / 68 rail), and the `EditorDrawer` engages. The Phase 20 harness never attached the visual tree to a window, which is why the overlay drawer was unverifiable.
- `FinalWin_CaptureScreens` (opt-in `HOTELPOS_FINALWIN_CAPTURE=1`, folder from `HOTELPOS_SCREENS_DIR`): 38 PNG + `primary-actions-report.txt`, `finalwin-layout-findings.txt` (empty = no control outside the window), `finalwin-truncated.txt`.
- `FinalWin_CapturePageHeaderLongTitles` (opt-in): 2 PNG.
- `FinalWin_RailHasTooltips_DrawerOverlays_FocusWalkReachesActions_TouchTargetsReported` (opt-in like the others: in one full-suite run the real window + Activate() left the shared UI thread blocked and the following render tests timed out): rail tooltips, rail icon centring, drawer overlay at 1024 and side column at 1920, real keyboard focus walk of the cashier screen at 1366 and 1024, touch-target report. Output: `screens-final-win/finalwin-checks-report.txt`.
- The window is 30 DIP taller than a real viewport would be (no title bar in the harness).

Sizes rendered (DIP, render DPI): 1920x1080@96, 1366x768@96, 1920x1080@144 (= 1280x720 DIP, i.e. 1920x1080 at 150 %), 1097x617@168 (1920x1080 at 175 %), 1024x768@96, 960x600@192 (the minimum window and 1920x1080 at 200 %), 1093x614@120 (1366x768 at 125 %). The existing 12-combination matrix test (`KeyScreens_RenderAtSupportedResolutionsAndDpi_WithoutBindingErrors`, binding + layout audit) is in the full run and green. Test data: 41-character user name "Venkataraghavan Subramanian Iyer (Waiter)" and 41-character restaurant name "Sri Venkateswara Pure Vegetarian Bhojanam", light and dark.

PNGs I opened and judged: shell 960x600 light, shell 1366 dark, users drawer 1024 light, kitchen 1024 dark, Day End 1024 dark (before fix) and 1366 light (after), waiter dashboard 1366 (before and after), My Tables 1024, cashier 1024/1366/960 light, page-header 960, overflow menu. The other PNGs were captured and are covered by the layout audit (empty findings) but not looked at one by one.

## Checks
| Check | Result |
|---|---|
| Expanded sidebar (232) alignment, nav icon/text, footer position | PASS. Icon column, labels, group headers, footer (avatar, name, role, terminal, 3 icons) aligned at 1366 and 1920, both themes. |
| Compact rail (68) alignment, footer | PASS with note: icons are centred (asserted +-4 DIP); the 6 DIP nav-list scrollbar shifts them 3 DIP left when the list scrolls (Admin has 35 items). At 960x600 the footer takes about 370 of 600 DIP so only 5-6 icons show before the list scrolls (known from Phase 20, not changed). |
| Tooltips on rail icons | PASS (automated): every visible nav item has a tooltip; every sidebar button has a tooltip. |
| 41-char user and restaurant name in sidebar and top bar | PASS. Both end in an ellipsis with a tooltip carrying the full name; nothing pushes layout. Top bar shows breadcrumb only (no user name). |
| Top-bar overflow menu | PASS after fix (D1). Menu content (theme, notification settings, change password, shortcuts, version) verified; the popup chrome itself is a separate OS window and is not in the PNG (the menu is rendered standalone). |
| PageHeader with long title + description + 3 toolbar buttons (960 and 1366, light/dark) | PASS. Title wraps to 2 lines, description wraps, toolbar stays right-aligned. |
| Grid clipping | FIXED (D2, D3); the audit of all screens is empty. Remaining: dashboard My Tables grid scrolls horizontally at 1366 and the Open column is off screen until scrolled (D8). |
| Cashier workspace at small sizes, Finalize / Pay / Void visible | PASS after fix (D4). Re-rendered at 960x600@192, 1024x768, 1093x614@120, 1366x768, 1920x1080, light and dark (`cashier-d4-*.png`, `cashier-d4-report.txt`): Finalize, Void and Complete payment are fully inside the visible page area, 44-56 DIP high, page does not scroll. Automated: `FinalWin_CashierPrimaryActions_AreInsideTheWindow_AndNotCovered` (5 sizes x 2 themes). Worst case 960x600 with the trial banner: Finalize/Void y=320-364, Complete payment y=474-530, page area ends y=572. |
| Editor overlay drawer below 1200 DIP | PASS. Users and Menu items at 1024 and 960: editor overlays both columns, right-aligned, shadowed, inside the window; at 1366 and 1920 it is a side column. Automated assertion added. |
| Keyboard: Tab reaches primary actions | PASS (automated focus walk): 57 stops at both 1366 and 1024; Finalize, Reopen, Split bill, Customer and Complete payment reached in logical order (sidebar toggle, nav, footer, banner, top bar, queue, bill, payment). Void is in the layout but disabled for an uninvoiced bill, so it is skipped by design. |
| Focus visuals | PASS (static): every focused button has `FocusVisualStyle` or a self-drawn focus trigger (list in the report is empty); nav items draw an inset 2 DIP ring. Not eyeballed on a PNG (RenderTargetBitmap does not draw focus adorners). |
| Touch targets >= 40 DIP | PARTLY FIXED (D5). Primary buttons are 44-56 high (Finalize/Void 44, Complete payment 56). Below 40 now: banner dismiss 28x28, status-bar Retry 38x20 and Discard 51x20. Fixed to 40: sidebar footer icons and toggle (were 36/32) and the four cashier queue shortcuts (were 36 high). Not changed: status-bar chips (28 DIP bar), banner dismiss. |
| Waiter table cards with paid orders | PASS after fix (D3). Paid / Completed chips (indigo) and merged table "T04 + T05, T06" render; amounts not cut. |
| Kitchen board order-notes row | PASS. Italic amber "Note: ..." line, wraps over 3 lines in the 340 DIP column, legible dark and light, does not push the item rows out. |
| Day End exceptions | FIXED (D2). |
| Device credential readiness | No screen exists (readiness is an API only, per fpg-security-notes ruling 6). The Devices grid with its enrolment column was rendered (1366 light, 1024 dark): no clipping. |
| Cash-received prompt on over-tender | PASS. Received 2000 on a 1,134.00 bill: "Change due 866.00" in the green box, Complete payment enabled and visible at 1366. (The rule itself - cash above the balance needs an explicit tendered figure - is view-model level and was not a layout matter.) |

## Defects
| # | Screen | Size / theme | What | Fixed |
|---|---|---|---|---|
| D1 | Top-bar overflow "more" icon | all, light and dark | The three dots were zero-length strokes (`h.01`), drawn about 1 DIP: the button looked empty, and it holds theme, password and shortcuts | Y (`Icons.xaml` Icon.more: three small circles) |
| D2 | Day End step 2, Exceptions card | 1024 dark, 1366 | Report lines were ellipsised: "No shift . INV-2026-000412 . T07 . Cas..." - the cashier and the approver (the point of the card) were cut | Y (`DayEndView.xaml` line label wraps; History view has its own template, unchanged) |
| D3 | Waiter dashboard "My Tables" grid | 1366 sidebar 232 | Fixed column widths cut text: "3 gues", "1 active o", "Ground Flo", "Completed" chip, "1,260.0", "Op(en)", headers "READY ITI", "LAST ACT" | Y (`DashboardView.xaml` Auto widths with minimums; Tables > My Tables SECTION column Auto). The grid now scrolls horizontally at 1366 after LAST ACTIVITY |
| D4 | Cashier workspace, stacked layout | 1024x768, 1093x614, 960x600 | Payment panel below the fold (Complete payment at y=1127 in a 768 window); Finalize hidden at 960x600/1093x614 | Y. Stacked layout now pins a Dock under the scrolling page: Finalize / Reopen / Void strip (same template, hidden in the bill card while stacked, `CashierWorkspaceView.IsStackedLayout` inherited property) plus the payment panel, whose own footer (Complete payment, shortcut legend) stays in view; the payment form scrolls inside its panel (max 40 % of the view, min 190). The cashier lowers the shell PageHost minimum height (520) to 380 while stacked so the Dock sits at the real bottom, and restores it on unload. Queue/bill above scroll (page min 560). 1366/1920 three-pane layout unchanged (re-rendered, same coordinates as before). |
| D5 | Sidebar footer icons, sidebar toggle, cashier queue shortcut buttons | all | 36x36, 36x32, 36 high (< 40 touch target) | Y (40x40 / 40) |
| D6 | Compact rail, 960x600 | all | Footer is about 370 of 600 DIP; the nav list shows 5-6 icons and scrolls (scrollbar shifts icons 3 DIP left) | N (design; the footer was just enlarged by 12 DIP by D5) |
| D7 | Rail nav icons | all | Orders, My Orders and Kitchen Display share the same list-style icon; only the tooltip tells them apart | N (cosmetic, icon set) |
| D8 | Dashboard / Tables My Tables grid | 1366 and below | The row Open button is the last column and is off screen until the grid is scrolled sideways | N (ledgered ruling: out of the 15-minute budget after D4; moving or pinning the column is a design change to a shared grid.) |
| D9 | Dashboard Active orders grid | 1366 sidebar 232 | WAITER "Arun (Waiter)" is shown as "Arun (..." (55 DIP) with a tooltip | N (ellipsis with tooltip is acceptable; widening would squeeze STATUS) |
| D10 | Status bar Retry / Discard, banner dismiss | all | 38x20, 51x20, 28x28 click targets | N (28 DIP status bar; mouse/admin strip) |

Coverage assertion note: `VisualTreeHelper.HitTest` is unreliable in the off-screen harness (it returns nothing even at 1920x1080 on the unchanged layout), so "not overlapped" is asserted as "inside the PageHost viewport rectangle" (below the top bar and banner, above the status bar, not scrolled away), and the PNGs were read for overlap.

## Desktop test result
Build 0 errors. Single full run reached 714 passed / 2 skipped / 0 failed in 3 m 5 s, then the testhost would not exit (stopped by hand, only the one started here; shared machine, other agents running tests) with 10 of 726 cases unreported. Re-run in partitions on the same build: FinalWin 8/8, everything except Rendering 700 passed + 1 skipped, Rendering except FinalWin 16 passed + 1 skipped. Total 726 cases: 724 passed, 2 skipped (offline outage test, live-API flow), 0 failed. See `fpg-uiwin-desktop.log`. Open: the testhost lingering after the suite (not diagnosed; the 5 new theory cases and the older FinalWin tests all complete in 7 s on their own).

## Could not be verified
- Touch input feel, real monitor DPI at 125-200 %, per-monitor DPI change, window chrome (real viewport is 30 DIP shorter than the harness), the real popup of the overflow menu and tooltips (separate OS windows, not in `RenderTargetBitmap`), focus rings in a PNG, animations, 2560x1440 and 3840x2160 (matrix test only checks bindings and the layout audit).
- No real-app run (no API, no DB here): all data is the seeded fake view-model data of the render harness.
- Device credential readiness has no Windows screen.

## Files
`Controls/` not touched. D4 also changed `Themes/Cashier.xaml` (new `Cashier.BillPrimaryActionsTemplate`) and `Modules/Billing/CashierWorkspaceView.xaml(.cs)`. Changed: `Resources/Icons.xaml`, `Modules/Cash/DayEndView.xaml`, `Modules/Dashboard/DashboardView.xaml`, `Modules/Tables/TableMapView.xaml`, `Modules/Billing/CashierWorkspaceView.xaml`, `Shell/ShellView.xaml`, test `Rendering/ScreenRenderingTests.FinalWin.cs`; evidence `screens-final-win/`, this file, `fpg-uiwin-desktop.log`.
