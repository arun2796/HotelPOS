# FPG-UIANDROID - final Android UI/UX verification (section 10)

Branch `fpg/uiandroid` (from 221e23b). Emulator only (AVD `hotelpos_e2e`, API 34, x86_64). **Physical-device testing is still PENDING** (no real phone here: no iQOO / Android 13, no real Wi-Fi to a laptop, no real keyboard/IME variants, no thermal/battery behaviour).

## Build under test

| Item | Value |
|---|---|
| File (outside the repo, never committed) | `C:\a-personal\release-final\android\HotelPOS-Staff-0.2.1-debugsigned.apk` |
| Size | 46,344,094 bytes (44.2 MiB) |
| SHA-256 | `f170696e707478894ef6d8854e89f0b61d75f0f4ccf1b3ecf1857e211321ea91` |
| Package / version | `com.hotelpos.staff`, versionName 0.2.1, versionCode 201 (`publish-android.ps1` formula), Release, debug-signed by the .NET Android toolchain (no release keystore, no password) |
| Command | `dotnet publish src\HotelPOS.Android -f net10.0-android -c Release -p:ApplicationDisplayVersion=0.2.1 -p:ApplicationVersion=201 -p:AndroidPackageFormat=apk -p:AndroidSdkDirectory=C:\Android\android-sdk -p:JavaSdkDirectory=<jdk-17> -o C:\a-personal\release-final\android-build6` then the `*-Signed.apk` copied |

Builds: 1 (baseline of 221e23b, installed and tested), 2 (chair-picker CSS), 5 (+ Back key fix, kitchen search, kitchen bar), 6 = final (+ landscape-tablet chair-picker compaction). Build 6 was installed, and re-checked for 1280x800 (builder), 600x960 (kitchen top bar), dark/1.3x builder, Back on the kitchen menu. The Back fix itself was verified on builds 5 and 6.

Server: throwaway API from this worktree (Development, port 5099, `http://10.0.2.2:5099` from the emulator) against the throwaway database `hotelpos_fpg_android` (dev demo seed: waiter1/kitchen1/manager1/cashier1, demo floor and menu). Backups disabled in the DB (`BackupEnabled=false`, `BackupPath` and `Backup__DefaultPath` pointed at a scratch folder; one catch-up dump landed in that scratch folder, nothing in `C:\ProgramData\HotelPOS\Backups`). The API was stopped and the database dropped at the end; the emulator was reset (`wm size/density`, rotation, font scale, night mode) and closed. Extra kitchen tickets were created through the API as waiter1 (takeaway orders).

Method note: the release WebView is not debuggable and exposes no accessibility tree to uiautomator, so checks were done with `adb input` coordinates and screenshots (read at reduced size). `wm size` was set in px at 420 dpi (dp x 2.625). Resizing the window recreates the activity, so after every size change the app reloads (route and sign-in survive; the builder draft survives).

## Viewport x check matrix

Legend: P pass, F fail, FX failed and fixed in this branch (re-verified on the final build), - not applicable / not run.

| Check | 360x640 | 393x852 | 412x915 | 600x960 | 800x1280 | 1280x800 | 852x393 land. |
|---|---|---|---|---|---|---|---|
| Waiter home / sign-in / server page | - | P | - | - | P | P | - |
| Order builder layout | P (dishes below fold; see note 1) | FX (chair picker) | P | P | P | FX (chair picker) | FX (cart bar, chair picker) |
| Menu vs chair picker placement | P* | FX | P | P | P | FX | FX |
| Bottom nav (phone) / rail (tablet) | P bottom nav | P bottom nav | P | P rail | P rail | P rail | P rail, five items incl. More (p21 fix 4 verified) |
| Kitchen board | P | P | P | FX (top bar) | P | P | - |
| Order-level note on the kitchen card | - | P (was missing at p21) | - | P | P | P | - |
| Item-level note on the kitchen card | - | P | - | P | P | P | - |
| Keyboard inset (server field, sign-in, item note sheet, review notes) | - | P | - | - | - | - | - |
| Back closes sheet/menu before leaving the page | - | FX | - | - | - | - | - |

`*` 360x640: header + search + chips + chair picker leave the first dish just below the fold (scroll needed); acceptable on a 640 dp phone, recorded as a note rather than a defect.

Other checks (393x852 unless stated):

| Check | Result |
|---|---|
| System navigation insets (gesture pill; 3 sizes + landscape) | P: content stops above the pill, rail clear of the cut area |
| Font scale 1.3 (kitchen board, waiter home) | P: no clipping; kitchen subtitle ellipsizes, station chips scroll sideways (reload to Home on the font change is normal activity recreation) |
| Dark theme (kitchen board incl. alert panel, order builder) | P |
| Rotation mid-order keeps the cart | P (1 item, chairs 1-2 kept across portrait -> landscape -> portrait) |
| Multiple drafts | P: unsent drafts of T01 listed under Orders (Resume / Discard); builder restores "Unsent items from earlier" per table; second draft (T03/T04) independent |
| Resume after HOME and reopen | P: server page state kept; signed-in session and kitchen board resume; cold start after an emulator crash restored the session |
| Order notes reach the kitchen | P: order-level note on the card (`ORDER_NOT...`, `ORDER_NOTE_api_*`) and item-level note (`Less spicy-item_note_X`, `item-note-here`) |
| Notifications | P: in-app alert panel with a red badge and "New ticket" entries while foreground; Android system notification while the app was in the background (HOME), foreground-service notice present; tapping it opened the app |
| Logout | P: confirmation sheet, Back cancels it, sign-out returns to Sign in, kitchen role sign-in works |
| Own-chair toast (p21 fix 3) | P: three frames from the Send tap to the table details show no "Chair N is no longer free" toast |
| Short-landscape rail (p21 fix 4) | P: all five rail items visible at 852x393 |
| Tablet sheets | P: More and New order are centred dialogs; Back closes them |

## Defects

| # | Screen / viewport | What | Fixed | Evidence |
|---|---|---|---|---|
| 1 | Hardware/gesture Back, every page except the first (phone 393x852; sheets, kitchen menu, review sheet) | The web view answered the Back key by walking its own history, so the sheet-first Back callback (AND-007) never ran: Back left the page and an open sheet/menu stayed on screen (unit tests passed because they call the shell directly). Fix: `MainActivity.DispatchKeyEvent` routes the Back key to the `OnBackPressedDispatcher` (sheet -> page history -> background). | Y | 17, 18, 19 |
| 2 | Kitchen board, all widths | `KitchenHeader` passed the literal `Value="Search"` to the search box: the box was pre-filled with the word "Search" and showed a clear button. Fix: `Value="@Search"` (+ bUnit test). | Y | 10 (before), 17/26 (after) |
| 3 | Kitchen top bar, 600-899 dp wide (600x960) | Brand, clock, pill, bell, theme and avatar did not fit: bell and the sign-out avatar fell off the right edge (kitchen user could not sign out). Fix: brand and clock hidden from 600 to 899 px. | Y | 16 (before), 26 (after) |
| 4 | Order builder, phones (360-412 wide) | Chair picker (legend, "available bills" line, drawn table box) filled the first screen; the first dish was off-screen. Fix (CSS only): those three repeating elements hidden on phones; chair buttons and bill letters unchanged. Table details keeps the legend. | Y | 04 -> 08, 21 |
| 5 | Order builder, 852x393 landscape phone and 1280x800 tablet | Two-line cart bar plus chair picker left almost no menu (about 40 dp visible); on the landscape tablet the dishes sat below the fold of the two-pane. Fix: slim one-row cart bar under 480 px tall; picker compaction also under 900 px tall. | Y | 06 -> 23, 22 -> 24 |
| 6 | 600-1024 wide, order builder | none found | - | - |

Not fixed / observations (not defects of this wave):

- Phone landscape is still a scrolled layout (order-type row, search and chips sit above the dishes); it is usable, not roomy.
- 360x640: dishes start just below the fold after the chair picker; 412 wide shows the four chairs as 3 + 1.
- With the keyboard up in the review sheet the Send button is hidden behind the keyboard (total and notes stay visible); Back/OK dismisses the keyboard first. Unchanged from p21.
- The first Send after typing a note sometimes needs a second tap on a slow emulator (first tap only dismissed focus). Possibly an emulator timing effect; not reproduced as a logic defect.
- Kitchen on a phone has no bottom nav; the top bar carries the four nav icons and the avatar signs out (works, not obvious).
- Emulator oddities, not app issues: with `-gpu swiftshader_indirect` the emulator process crashed twice (access violation in qemu) on opening a sheet; the run continued with `-gpu host`. Large `wm size` values show the emulator's taskbar (dock strip at the bottom of 600+ screenshots).

## Tests

`dotnet test tests/HotelPOS.Client.Tests` once, fully, after the source fixes: **485 passed, 0 failed, 0 skipped** (`evidence/fpg-uiandroid-client.log`). One bUnit test (`TheKitchenSearchBox_ShowsTheSearchText_NotTheWordSearch`) was added afterwards and run with the `ShellModeAndBackTests` filter (32 passed); the Client suite is therefore 486 tests.

## Pending

- Physical devices (owner's iQOO / Android 13, a tablet, the venue Wi-Fi, OEM battery settings, real keyboards, thermal printing).
- Release signing: the APK is debug-signed (cannot update a release-signed install; uninstall first). Final production APK needs the owner's keystore (not touched).
- Predictive-back / Android 15-16 behaviour (manifest has no `enableOnBackInvokedCallback`; the key-event path was verified on API 34 only).
- Screenshots are in `evidence/screens-final-android/` (26 PNGs, reduced size; some are montages of several states).
