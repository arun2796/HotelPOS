# 15 Device Compatibility Matrix

Reconciled 2026-12-04. Status words: **Automated-pass** (a WPF/bUnit test at that size passed; binding + layout audit only, not an eye-check), **Spot-checked** (a person or agent looked at a screenshot or
operated it once, no test), **Not run**, **PENDING** (needs hardware or a person that no run has provided), **Checked (emulator)** or **Checked (render harness)** (operated or rendered and looked at, not a test and not a real device). Nothing here is a physical-device result unless the row says so. Detail and cell-by-cell grids: `34_UX_TEST_MATRIX_STATUS.md`.

## 1. What hardware and environments were actually used

| Environment | Used for | Facts |
|---|---|---|
| Developer laptop (i5-1235U, 12 logical cores, 15.7 GB, Windows 11 Pro 10.0.22621) | all builds, all five suites, load tests, WPF render tests | the only physical machine used |
| Windows Sandbox (clean Windows 11 Enterprise 10.0.22621, no .NET, no PostgreSQL, no VC++ runtime, reports a battery) | server installer 0.1.2, 0.2.0, 0.2.1 install/upgrade/leftover/port-in-use runs and one fresh 0.3.0 install, Healthy (36) | emulated PC, not a real second machine |
| Android emulator `hotelpos_e2e` (API 34, x86_64) | APK 0.2.0 build 2 spot-check (p21-android); final verification on a debug-signed 0.2.1 build against a throwaway API (`fpg-uiandroid-notes.md`) | not a phone; host loopback only (`10.0.2.2`) |
| Real Android phone / tablet | nothing | PENDING (owner phone is an iQOO on Android 13, never used) |
| Real Windows 10 laptop on battery with antivirus (the client's machine that failed install) | nothing | PENDING; the failure was reproduced in the sandbox only for cause A |
| Thermal receipt/KOT printer, cash drawer, second PC on the LAN, real Wi-Fi AP | nothing | PENDING |

## 2. Windows desktop (UX10): 7 sizes x 5 scales

Automated check: `ScreenRenderingTests.KeyScreens_RenderAtSupportedResolutionsAndDpi_WithoutBindingErrors` (no WPF binding error, no control outside the window). Render DPI steps: 125 % = 120 dpi, 150 % = 144 dpi.

| Physical size | 100 % | 125 % | 150 % | 175 % | 200 % |
|---|---|---|---|---|---|
| 1024x768 | Automated-pass | Not run | Not run | Not run | Not run |
| 1280x720 | Automated-pass | Not run | Not run | Not run | Not run |
| 1366x768 | Automated-pass | Automated-pass | Not run | Not run | Not run |
| 1600x900 | Not run | Not run | Not run | Not run | Not run |
| 1920x1080 | Automated-pass | Automated-pass | Automated-pass | Checked (render harness: 1097x617 DIP @168 dpi) | Checked (render harness: 960x600 DIP @192 dpi) |
| 2560x1440 | Automated-pass | Not run | Automated-pass | Not run | Not run |
| 3840x2160 | Automated-pass | Not run | Not run | Not run | Automated-pass |

11 of 35 cells are automated render-pass; the final Windows verification (`fpg-uiwin-notes.md`) added two "Checked (render harness)" cells (1920x1080 at 175 % and 200 %), so 22 cells are still not run. DPI is simulated by `RenderTargetBitmap`, not a real monitor. Spot-checked in Phase 20 (35 PNGs in `evidence/screens-p20/`, about 18 looked at): 1366x768 sidebar 232, 1024x768 rail 68, 1093x614 @120 dpi (= 1366x768 @125 %),
960x600 @192 dpi (= minimum window / 1920x1080 @200 %), light and dark. Seven layout defects were found and fixed (dashboard TOTAL cell, quick-tender buttons, bill header badge, cashier pane collapse, reopen caption, devices
columns, floor tile text colour). Not checkable by render: real monitors at 125/150/200 %, touch, maximize over the taskbar (render host has no 30 DIP title bar), animations, per-monitor DPI change, the real overlay editor drawer.

| Other item | Status |
|---|---|
| Resize between minimum (1024x680) and maximised | Not run |
| Maximized over a taskbar | PENDING (the harness window is 30 DIP taller than a real viewport; no real window run) |
| Touch targets, scroll, on-screen keyboard | PENDING on real touch hardware. Sizes measured in the harness: primary buttons 44-56 DIP; sidebar footer icons and cashier queue shortcuts raised to 40 (D5); open: status-bar Retry/Discard and banner dismiss 20-28 DIP (D10) |
| 2560x1440 and 3840x2160 eye-check | Not run (binding + audit only) |
| Dark theme, high-contrast theme | dark: spot-checked in part (p20); high contrast: Not run |
| Windows 10 (client laptop) vs Windows 11 | Windows 11 only (dev laptop + sandbox); Windows 10 PENDING |
| **Windows UI verification (done, render harness)** | `fpg-uiwin-notes.md` + `evidence/screens-final-win/`: screens hosted in a real off-screen Window at 1920x1080@96, 1366x768@96, 1920x1080@144, 1097x617@168, 1024x768@96, 960x600@192, 1093x614@120; about 14 PNGs looked at, the rest covered by an empty layout audit. PASS: sidebar and rail alignment, rail tooltips, 41-character names ellipsised with tooltip, long page header, editor drawer overlays below 1200 DIP, keyboard focus walk reaches Finalize and Complete payment, kitchen order-note row, over-tender "Change due" prompt. Fixed: D1 overflow icon, D2 Day End exceptions, D3 dashboard My Tables widths, **D4 cashier Finalize / Void / Complete payment visible at 960x600, 1024x768 and 1093x614 (automated assertion)**, D5 touch targets. **Open: D6 rail footer takes about 370 of 600 DIP, D7 three identical rail icons, D8 My Tables Open column off screen at 1366, D9 ellipsised waiter name, D10 small status-bar targets.** Not tried: touch, real monitors at 125-200 %, per-monitor DPI change, real popups, 2560x1440 and 3840x2160 by eye |

## 3. Android (UX11): 9 viewports

No automated layout test exists (bUnit has no viewport, CSS layout or WebView). Final verification on one emulator (API 34, debug-signed 0.2.1 build, `fpg-uiandroid-notes.md`, 26 screenshots in `evidence/screens-final-android/`). "Checked (emulator)" is not a real device.

| Viewport | Class | Portrait | Landscape | Large font | Keyboard |
|---|---|---|---|---|---|
| 320x568 | small phone | Not run | Not run | PENDING | PENDING |
| 360x640 | phone | Checked (emulator: order builder, kitchen board, bottom nav; first dish just below the fold, noted) | Not run | PENDING | PENDING |
| 375x812 | large phone | Not run | Not run | PENDING | PENDING |
| 393x852 | large phone | Checked (emulator: sign-in, home, tables, details, builder, review, send, kitchen board, notes, notifications, logout, drafts, resume, dark) | Checked at 852x393 after fix 5 (slim cart bar; scrolled layout, usable not roomy) | Checked (emulator, 1.3x: kitchen, home, builder) | Checked (emulator: server field, sign-in, item note, review notes); Send button still hidden behind the keyboard in the review sheet (open) |
| 412x915 | large phone | Checked (emulator: order builder; chairs 3 + 1) | Not run | PENDING | PENDING |
| 600x960 | 7-inch tablet | Checked (emulator: builder, rail; kitchen top bar fixed at 600-899 dp, fix 3) | - | PENDING | PENDING |
| 800x1280 | 10-inch tablet | Checked (emulator: builder, kitchen, sheets as centred dialogs) | - | PENDING | PENDING |
| 960x600 | tablet landscape | - | Not run | PENDING | PENDING |
| 1280x800 | 12-inch tablet landscape | - | Checked (emulator: builder after chair-picker compaction, fix 5; kitchen) | Checked once (dark + 1.3x builder) | PENDING |

Defects found by the final emulator verification and fixed (re-checked on the final build): hardware Back bypassed the sheet back stack, kitchen search box pre-filled with "Search", kitchen top bar overflowed at 600-899 dp (sign-out unreachable), chair picker pushed the first dish off phones, landscape cart bar and chair picker left almost no menu. The p21 fixes (own-chair toast, short-landscape rail with five items) were verified on the emulator. Open, not fixed: phone landscape is a scrolled layout; Send hidden behind the keyboard in the review sheet; first Send after a note may need a second tap on a slow emulator (not reproduced as a logic defect). 320x568, 375x812 and 960x600 were not run. Android versions covered: API 34 emulator only; API 26 (minSdk) and 35+ (predictive back) PENDING.

| Other item | Status |
|---|---|
| Breakpoint logic (<600 bottom nav, 600-1023 rail, >=1024 two-pane builder) | Automated-pass at C# level (`ViewportState`, bUnit markup); CSS grid Not run |
| No clipped text / overlaps / horizontal overflow at the 9 viewports | Not run |
| Hardware Back closes sheets | `ShellState.HandleBackAsync` Automated-pass; the Activity Back key was found broken and fixed, then Checked (emulator API 34, screens 17-19); Android 15/16 predictive back and a real phone PENDING |
| Edge-to-edge insets, font scale 1.3 | Checked (emulator: gesture pill at three sizes and landscape; 1.3x kitchen and home). Cutouts and pinch zoom PENDING (real device) |
| Kitchen on a tablet, dark theme, Tamil text, notifications, background alerts | Checked (emulator): kitchen at 800x1280 and 1280x800, dark theme, in-app alert panel and an Android system notification with the app in the background, order and item notes on the card. Tamil text and OEM battery behaviour PENDING |
| **Android UI verification (done, emulator only)** | `fpg-uiandroid-notes.md`: 6 viewports plus rotation mid-order, keyboard, font scale 1.3, dark, notes to the kitchen, notifications, logout, several drafts, resume after Home. 5 defects fixed, 2 open (above). **Physical devices remain PENDING** (owner iQOO / Android 13, a tablet, venue Wi-Fi, real IMEs, thermal behaviour). The APK is debug-signed; production signing needs the owner keystore |

## 4. Peripherals and network
| Item | Status |
|---|---|
| Thermal receipt printer, KOT printer per station, cash drawer pulse | PENDING (ESC/POS bytes and PDF tested; no device) |
| Network printer vs USB/local printer, no paper, offline printer | PENDING |
| Phone on the laptop's Wi-Fi to `http://<ip>:5000`, HTTPS 5001 with LAN certificate | PENDING (Windows Public-profile firewall trap documented in 36) |
| Second Windows terminal against the server | PENDING |
| Internet cable pulled while LAN stays up | PENDING (35 section J) |
