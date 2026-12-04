# Phase 21 (Android) - debug-signed APK 0.2.0 for the client test build

Branch `feature/p21-android` (from 5cfe08e, version 0.2.0 in `Restaurant_Pos/build/version.props`). Binaries are NOT in git.

## 1. What was built

| Item | Value |
|---|---|
| File | `C:\a-personal\release-0.2.0\android\HotelPOS-Staff-0.2.0-debugsigned.apk` |
| Size | 46,674,744 bytes (44.5 MiB) |
| SHA-256 | `6a3c2d54e920780fbaa8b4e2d03183c35773ef22d5834e5af1389ae6b520ea12` |
| Package | `com.hotelpos.staff`, versionName `0.2.0`, versionCode `200` (0*10000 + 2*100 + 0, same formula as `publish-android.ps1`) |
| SDK / ABIs | minSdk 26 (Android 8.0), targetSdk 36; arm64-v8a, armeabi-v7a, x86_64 |
| Signature | APK Signature Scheme v2 + v3, verified with apksigner; certificate `CN=Android Debug, O=Android, C=US` (the .NET Android debug key, not a release key) |

Command (the repo script was not used: it only signs with the release keystore and prompts for its password, which this task must not handle; the same publish arguments minus the keystore options were run, so the .NET Android toolchain signs with its debug key):

```
dotnet publish src\HotelPOS.Android -f net10.0-android -c Release -p:ApplicationDisplayVersion=0.2.0 -p:ApplicationVersion=200 -p:AndroidPackageFormat=apk -p:AndroidSdkDirectory=C:\Android\android-sdk -p:JavaSdkDirectory="C:\Program Files\Microsoft\jdk-17.0.20.101-hotspot" -o C:\a-personal\release-0.2.0\android-build
```

The file `com.hotelpos.staff-Signed.apk` from that output was renamed to the file above. No build failure occurred (three builds, all exit 0; no stale-obj cleanup was needed in this fresh worktree). The APK is a Release build (not `android:debuggable`), so `debug-overrides` in the network config (user-CA trust) does NOT apply to it: the client app trusts the system CA store only, which is irrelevant for plain HTTP.

## 2. Verified by reading the built APK (aapt2 / apksigner, no run)

- Manifest: `usesCleartextTraffic=true` and `networkSecurityConfig=@xml/network_security_config`; versionName 0.2.0 / versionCode 200.
- Compiled `res/xml/network_security_config.xml`: `<base-config cleartextTrafficPermitted="true">` with system trust anchors. `base-config` applies to every host, so HTTP to a private LAN address such as `http://192.168.x.y:5000` is permitted (Android cannot match CIDR ranges, hence the app-wide allowance; documented exception SEC-011 / `docs/ops/02-lan-and-firewall.md` section 6). No config defect found; no change made.

## 3. What was run before the owner narrowed the task to build-only (emulator `hotelpos_e2e`, API 34, x86_64)

Before the scope change arrived, an existing emulator and a throwaway API/database were used against build 2 of the app. Honest account:
- APK installed on the emulator (after uninstalling an existing 0.1.1 install: `INSTALL_FAILED_UPDATE_INCOMPATIBLE`, signatures do not match, which confirms that a debug-signed APK cannot upgrade a release-signed install).
- Server page, "Test connection" over cleartext HTTP to `http://10.0.2.2:5099` (a private address) succeeded: "Connected to HotelPOS Restaurant (server version 0.2.0)", Save, sign-in as waiter1, Home, Tables, Table details, order builder, review sheet, Send (order #1001), More sheet, sign-out, sign-in as kitchen1, Kitchen board, Accept. Phone 393x852 dp; tablet 600x960, 800x1280 and 1280x800 landscape for the order builder; phone landscape 852x393 looked at once.
- Screenshots: `evidence/screens-android-p21/` (19 PNGs, shrunk to 40%/30%). After the scope change the emulator, the API (processes I started) and the throwaway database `hotelpos_p21_android` were stopped/dropped, and the emulator window size and density were reset. No real database or ProgramData install was touched.

### Defects found, fixed in source (committed)

| # | Screen / viewport | Defect | Fixed | Verified |
|---|---|---|---|---|
| 1 | Order builder menu cards, phone 393 (any Android WebView) | `.item-card` is a `<button>` used as a flex column; Chromium's button default `align-items:flex-start` shrank the picture box to the width of the dish initials (a thin grey strip, rest white). With real photos the image would have collapsed the same way. Fix: `align-items: stretch` on `.item-card` (`waiter.css`). | Y | Y on emulator (`08-menu-picture-box-after-phone393.png`) |
| 2 | Any page with a text field, Android 11-14 (owner's phone is Android 13): review sheet "Order notes", sign-in | On-screen keyboard covered the focused field and the Send button: `MainActivity` applied the keyboard inset only on API 35+, and its insets listener consumes insets, so on API 30-34 nothing resized the web view. Fix: apply the IME inset from API 30 (`MainActivity.cs`). | Y | Y on emulator (`13-*`, `14-*`; in the sheet the notes field is now visible above the keyboard, the Send button is reachable after the keyboard is dismissed or by scrolling the sheet) |
| 3 | Order builder after Send, phone | Toasts "Chair 1 is no longer free (Arun)" about the chairs the waiter's own just-sent order took (realtime refresh before navigating). Fix: `_leaving` flag skips that toast once an order was sent (`OrderBuilderPage.razor`). | Y (code) | NO - built in the final APK, not run |
| 4 | Waiter nav rail, phone held sideways (>=600 px wide, <480 px tall) | Five 64 px rail items push "More" off the screen (it needs a scroll). Fix: compact 44 px items for that size only (`responsive.css`). | Y (code) | NO - built in the final APK, not run |

The final APK (hash above) is build 3 and contains all four fixes; fixes 1 and 2 were verified on build 2 (identical code for those two), 3 and 4 were never run.

### Observed, NOT fixed (for the owner)

- Phone landscape (852x393): top bar plus the sticky cart bar leave about 215 dp for the menu, and the chair picker sits above the dishes, so browsing is cramped. Waiters normally hold phones upright; a compact landscape layout would be a design change.
- On phones the chair picker sits above the dish list, so the first dishes are below the fold (scroll needed). Design decision.
- The Order notes typed in the review sheet ("no_ice") did not show on the Kitchen board ticket (item-level note "Parcel" did). Not investigated: it may be by design (order-level note shown elsewhere) or a defect; needs a check on the Windows client.
- Kitchen on a phone has no bottom navigation; sign-out is the avatar button. Works, not obvious.
- Status chip colours (Available, Occupied, Sent to kitchen, Preparing, Mark ready) looked correct on the screens viewed.

## 4. NOT verified

- No real phone, no real Wi-Fi to the laptop (emulator host loopback `10.0.2.2` only), no iQOO / Android 13 run.
- Release signing and the release keystore (never used); upgrade over the 0.1.x release-signed app (it fails by design: uninstall first).
- Fixes 3 and 4 on any device; the final APK itself (build 3) was never installed or launched.
- Android 15+ behaviour of fix 2 (the 35+ path is the previous behaviour, unchanged); notifications, background alerts, printing, the Station tab, my-orders, kitchen on a tablet, dark theme, Tamil text.
- The Windows firewall rule / Public profile on the client's laptop.
- Phase 15/20 layout checks on a full set of viewports: only the ones listed in section 3 were seen.

## 5. Install steps for the client's phone (short)

1. Laptop: start HotelPOS (server on port 5000). Laptop and phone must be on the SAME Wi-Fi (not guest Wi-Fi / mobile data). On the laptop the Wi-Fi network profile must be **Private** (Settings > Network > Wi-Fi > the network > Private); the firewall rule for port 5000 does not apply to **Public** networks, and then the phone gets "No HotelPOS server answered". Find the laptop IP with `ipconfig` (IPv4 Address, e.g. 192.168.1.23). Check from the phone's browser: `http://192.168.1.23:5000/api/system/info` should show JSON.
2. Phone: if an older **HotelPOS Staff** (release-signed 0.1.x) is installed, **uninstall it first** (a debug-signed APK cannot update a release-signed install; its data is removed).
3. Copy `HotelPOS-Staff-0.2.0-debugsigned.apk` to the phone (USB, cloud drive, or message), open it, and allow "Install unknown apps" for the app you opened it from when Android asks. Tap Install (Play Protect may warn about an unrecognised developer: choose Install anyway).
4. Open **HotelPOS Staff**. On the first screen enter the server address as `http://<laptop-ip>:5000` (scheme `http://`, no trailing path), tap **Test connection** until it says "Connected to <restaurant>", then **Save**.
5. Sign in (choose Waiter or Kitchen for the device). Allow notifications and "always run in background" when asked.

Later updates of this test build must also be debug-signed with the same debug key (built on the same PC; the key is created per PC), otherwise uninstall first.

## 6. Decisions for the owner

1. Debug-signed test APK vs the real release: the production APK must be signed with the release keystore (needs the owner's password); installing it over this test build needs an uninstall first. Keep the debug APK out of any customer-facing `/updates` folder.
2. Whether to keep fixes 3 and 4 (untested) or have the Android keyboard/landscape rework verified on the owner's iQOO phone before the client test.
3. Phone landscape layout and the chair-picker-above-menu order on phones (design changes, not done).
4. Whether order-level notes must appear on the Kitchen ticket (needs a check, see section 3).
