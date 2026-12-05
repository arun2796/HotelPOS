# 36 Release Deployment Report (installers 0.2.0 / 0.2.1 / 0.3.0, Android APK 0.2.0 / 0.3.0)

Reconciled and extended 2026-12-04 (0.3.0 sections 8-11 at the end, written after the reconciliation) from `evidence/p21-win-notes.md`, `evidence/p21-android-notes.md`, `evidence/p21-sandbox-0.2.1/` and `evidence/fpg-migration-notes.md`. Binaries are NOT in git (kept under
`C:\a-personal\release-0.2.0\` and `C:\a-personal\release-0.2.1\`; originals in the gitignored `Restaurant_Pos\artifacts\installers\`). Nothing here has been signed by a release certificate or a release keystore.

## 1. What was built

| Artefact | Built from | Size | SHA-256 |
|---|---|---|---|
| `HotelPOS-Server-Setup-0.2.0.exe` | branch `feature/p21-win` (from 5cfe08e: Phases 1-20 + version bump), `-SkipTests` | 145,476,624 | `A7F9C2E456D3474627BCA45B8489668A01BFF58041AAE3D37E681F62604A1A89` |
| `HotelPOS-Client-Setup-0.2.0.exe` | same | 50,108,418 | `31EEF673D9FE1570C514A0556746B76537D4ADA22102924E08FCEC6D9B79E523` |
| `HotelPOS-Server-Setup-0.2.1.exe` | main 37dc827 + installer hardening (branch `fix/installer-vcredist-wt`, `-SkipTests`) | 169,240,996 | `B8D27575F82F3BA406B34FAA90382349C6064A68E771C9875A63781CC10432B3` |
| `HotelPOS-Client-Setup-0.2.1.exe` | same | 50,111,880 | `280ED4334704872C082727958A0EF0F4D51DB775C59476C258D342D7803D2A47` |
| `HotelPOS-Staff-0.2.0-debugsigned.apk` (`com.hotelpos.staff`, versionCode 200, minSdk 26, targetSdk 36, arm64-v8a/armeabi-v7a/x86_64) | branch `feature/p21-android` | 46,674,744 | `6a3c2d54e920780fbaa8b4e2d03183c35773ef22d5834e5af1389ae6b520ea12` |

Contents of the server installer: self-contained win-x64 API, bundled ASP.NET Core runtime 10.0.8, bundled PostgreSQL 18.6 (includes `btree_gist`), `HotelPOSApi` and `HotelPOSDb` services, firewall rules
(Private profile only), per-install random JWT key, forced admin password change, backup scheduler, signed `updates\latest.json`. 0.2.1 adds a bundled Microsoft-signed `vc_redist.x64.exe` 14.44.35211.0
(installed only when missing), XML-registered initdb task, cleanup of half-created clusters, next-free-port fallback, last PostgreSQL log lines in error text, and stop-services-before-replace.

## 2. Important: what the 0.2.0 / 0.2.1 installers do NOT contain (0.3.0 contains the gap-closure work up to b5d554d, sections 8-11)
The 0.2.0/0.2.1 installers contain Phases 1-20 (main 37dc827). They do **not** contain the gap-closure work on `feature/final-production-gap-closure` (751edf8..221e23b): payment never confirms
collection (BD-04b), explicit-Departed chair release and chair-based keypad Occupy (BD-29/30), cash over-tender rule (D1), reservation hold job and waitlist promotion (BD-31/32), device secret verified on every HTTP call and the
credential-readiness endpoint, order-level cooking note on the board card, receipt-printer-throws fix. **A release candidate must be rebuilt from the release commit** (after wave 2) and re-tested; the current files are for the client test only.

## 3. Facts and limits (read before giving files to anyone)
- **Unsigned:** no Authenticode certificate; Windows SmartScreen shows "More info > Run anyway". The vendor key signs only the update manifest.
- **APK is debug-signed** (CN=Android Debug). It cannot upgrade a release-signed install (uninstall first) and must stay out of any customer-facing `/updates` folder. A **production APK needs the owner's release keystore and password**
  (`publish-android.ps1` prompts for it; no agent handled it). Register row SEC-013 is BLOCKED on this.
- **Trial licence:** a new server starts a 7-day trial allowing 10 terminals; a longer client test needs a vendor-signed licence key (docs/ops/08).
- **Silent server install does not work on a new installation** (the wizard validates the database and admin password fields); use the wizard. The client installer accepts `/VERYSILENT /API=`.
- **Wi-Fi profile must be Private** for the firewall rule to apply; on a Public network the phone gets "No HotelPOS server answered". The LAN certificate lists the IPs present at install time; a changed DHCP address breaks HTTPS until `new-lan-certificate.ps1` is re-run (give the laptop a reserved address).
- `Seed.AdminPassword` stays in `appsettings.Production.json` after first start (file ACL Administrators/SYSTEM only); clearing it is an open small change.
- `Cash.AttributionCutoverUtc` must equal the deploy time on a real client database.

## 4. Verification actually performed

| Check | Result | Evidence |
|---|---|---|
| Published 0.2.0 API started against an empty database owned by a non-superuser role: 42 migrations through Phase49, `btree_gist` created by the owner role, exclusion constraint present, `/health` Healthy, admin login with `mustChangePassword` | PASS | p21-win section 2 |
| 0.1.2 server installer driven through its wizard in Windows Sandbox: both services up, Healthy, admin login, sample data, 28 migrations | PASS | p21-win section 2 |
| 0.2.0 upgrade over 0.1.2 in the sandbox | STARTED, stopped on a scope change: **result unknown** | p21-win |
| Migrations Phase32-Phase49 (19) on a scratch COPY of the local dev database + synthetic legacy-shape rows: 34/34 checks, money and invoice facts identical, API start Healthy, Down path to Phase31 clean and re-apply, restore from dump proven | PASS (not a real client DB; 3 orders only) | fpg-migration |
| **0.2.1 server installer, clean Windows 11 sandbox, battery present, no VC++ runtime:** (i) fresh install: runtime installed, cluster created, services Running, `/health` Healthy, apiVersion 0.2.1 | PASS | p21-sandbox-0.2.1 `run.log`, `shot-06` |
| (ii) second Setup run over the first with empty fields: services stopped and replaced, cluster reused, Healthy | PASS (after two defects found and fixed) | `shot-12` |
| (iii) leftover folder with junk and a PG_VERSION but no pg_control: removed, new cluster, Healthy | PASS | `shot-18` |
| (iv) TCP 5432 held by another program: bundled PostgreSQL on 5433, config and connection string agree, Healthy | PASS | `shot-24` |
| (v) direct-initdb fallback (`HOTELPOS_INITDB_DIRECT=1`) | NOT VERIFIED (run stopped; result unknown) | boxes.txt |
| 0.2.1 client installer | built, never run | - |
| Desktop app launching on a clean PC; any printer; a phone on Wi-Fi; HTTPS from the phone | NOT VERIFIED | - |
| Full test suite against the installer builds | NOT RUN (`-SkipTests`; the suite was green on the source at 84b703b for 0.2.0) | - |
| APK: manifest and compiled network config read (cleartext to private LAN allowed, system CAs only, not debuggable); installed and operated on emulator API 34 (build 2: sign-in, tables, builder, send, kitchen accept); final APK (build 3) itself never installed | PARTIAL | p21-android sections 2-4 |

## 5. Client-reported failures and what was done (0.2.0 -> 0.2.1)
The client reported two failures on a Windows 10 laptop. **Error A** ("initdb wrote nothing", task state Queued): reproduced in Windows Sandbox (it reports a battery): a task made with plain `schtasks /Create` does not start on battery power
and 0.2.0 only waited while the state was "Running". Fixed in 0.2.1 (task registered from XML with battery/idle limits off, wait for initdb's own end marker, direct-initdb after 60 s) with the sandbox runs (i)-(iv) above. The missing Visual C++
runtime was **not** the reproduced cause (0.2.0 installed fine on a clean Windows 11 without it); the runtime step is a safeguard. **Error B** (`HotelPOSDb` did not start): cause on that laptop **unknown, not reproduced**; likely causes
(half-created cluster, port 5432 in use, data-dir ACL, slow start) are now handled and the error text carries the last PostgreSQL log lines. **Not verified on the client's real laptop.** Ask the client to retry 0.2.1 plugged in and on battery and to send
`configure-server.log` and the newest `pg\data\log` file if B recurs.

## 6. Release gate status
| Gate (AC2) | Status |
|---|---|
| Full regression on the release commit | green on 221e23b (5 suites, 33); after wave 2 the suites were re-run per branch (33 "Final runs") and CI is green on main 9f5c82c and PR #8 (run 47379506968); no single five-suite run on the 0.3.0 commit by an agent; the 0.3.0 installers were built with `-SkipTests` |
| Release builds from the release commit | DONE for 0.3.0 (section 8: b5d554d + version bump e40c17d, installers and debug-signed APK in `C:\a-personal\release-0.3.0`); the 0.2.x installers are superseded. Code merged after it (duplicate-event fix 9d4f26d, FLR-022 f9d8d9b, CI changes) is NOT in these files |
| Windows installers generated and verified | 0.3.0 generated (unsigned); one fresh install verified Healthy in a sandbox, not on a real PC; upgrade, leftover, port-held scenarios not repeated for 0.3.0 |
| Signed APK | NOT DONE (needs the owner's keystore) |
| Real Android devices, physical thermal printers, multi-device operation | NOT DONE |
| Backup + restore, migrations | restore proven on a scratch copy; Windows service upgrade path partly in the sandbox; real client data NOT DONE |
| Owner UAT approval | NOT DONE (35) |

## 7. Decisions the owner still has to take
Run the clean-PC sheet (docs/ops/10, adapted: PostgreSQL is bundled) before the next client file hand-off; buy or skip Authenticode signing; trial length vs a signed licence; clear `Seed.AdminPassword` after first start;
let the installer set the Wi-Fi profile to Private or keep warning; provide the release keystore; run the migrations on a copy of the client's real data before any real venue upgrade.

---

## 0.3.0 (final gap-closure build, 2026-12-04)

### 8. What was built
Built from branch `fpg/release`: `b5d554d` (all gap-closure fixes merged: BD-04b, BD-29..BD-32, cash over-tender, device secret on every call, UI/UX fixes) plus `e40c17d` (version bump to 0.3.0 in `build/version.props`, the only change).
Files are outside the repo in `C:\a-personal\release-0.3.0\` (never committed). Installers: `build\publish.ps1 -SkipTests` (the full suite is verified separately). APK: the `publish-android.ps1` publish arguments minus the keystore options
(`dotnet publish src\HotelPOS.Android -f net10.0-android -c Release -p:ApplicationDisplayVersion=0.3.0 -p:ApplicationVersion=300 -p:AndroidPackageFormat=apk -p:AndroidSdkDirectory=C:\Android\android-sdk -p:JavaSdkDirectory=<jdk-17>`), so the .NET Android toolchain signed it with its debug key. No release keystore or password was read or used.

| Artefact | Size | SHA-256 |
|---|---|---|
| `HotelPOS-Server-Setup-0.3.0.exe` | 169,246,524 | `1F8112561F6C87379D25E98A7D327B13DDD43FADF3EDF5E79AC6A9508D44321E` |
| `HotelPOS-Client-Setup-0.3.0.exe` | 50,122,959 | `03C505DCAFC75A224361C5EF5C8F2ED35AF0FFEF5E3CB2BC329072A19B6C2775` |
| `android\HotelPOS-Staff-0.3.0-debugsigned.apk` (`com.hotelpos.staff`, versionCode 300, minSdk 26, targetSdk 36, arm64-v8a/armeabi-v7a/x86_64) | 46,682,936 | `854C0C5F07FDFD84DDE58A442FE2D6F5FAB6BD2B83BF262514BB5B56793BE10B` |

Also in the folder: `CLIENT-TEST-GUIDE.md` (0.3.0 wording and "what is new"), `publish.log`, `android-publish.log`, `version.txt`, `sandbox\` (runner scripts and results).
Bundled: ASP.NET Core runtime 10.0.8, PostgreSQL 18.6, `vc_redist.x64.exe` 14.44.35211.0 (25,635,768 bytes, SHA-256 `CC0FF0EB1DC3F5188AE6300FAEF32BF5BEEBA4BDD6E8E445A9184072096B713B`).
`updates\latest.json` inside the server installer: version 0.3.0, client installer SHA-256 as above, signed with the vendor key (publish.ps1 refuses to build without it).

### 9. Verified
| Check | Result |
|---|---|
| vc_redist Authenticode | `Get-AuthenticodeSignature` Status Valid, signer `CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US` (publish.ps1 also refuses to bundle anything else) |
| Version inside binaries | installer metadata ProductVersion 0.3.0 (both setups); `server\HotelPOS.Api.exe` / `.dll` and `client\HotelPOS.Desktop.exe` FileVersion 0.3.0.0, ProductVersion 0.3.0 |
| APK (aapt2 / apksigner 36.0.0) | versionName 0.3.0, versionCode 300; APK signature v2 + v3 verify; one signer `CN=Android Debug, O=Android, C=US` (cert SHA-256 `bf059e09...dd4fa`); not `android:debuggable`; `usesCleartextTraffic=true` with a network-security-config whose base-config permits cleartext and trusts system CAs only (`debug-overrides` user-CA trust does not apply to a non-debuggable build); `allowBackup=false` |
| **Windows Sandbox, one clean install (Windows 11 Enterprise 10.0.22621, battery present, no VC++ runtime, no PostgreSQL):** server installer driven through the wizard | PASS: wizard finished, exit code 0; VC++ 14.44.35211 installed by Setup; `HotelPOSApi` and `HotelPOSDb` Running; cluster created (PG_VERSION and pg_control present); PostgreSQL on 5432; `/health` **Healthy**; `/api/system/info` **apiVersion 0.3.0**, minClientVersion 0.1.2. Evidence: `evidence/fpg-release-0.3.0-sandbox/` (`run.log`, configure-server and initdb logs, PostgreSQL log, end screenshot) |

Only the fresh-install scenario was run (time budget); the 0.2.1 re-run, leftover-folder, port-held and direct-initdb scenarios were NOT repeated, and `server.iss` / `configure-server.ps1` are unchanged since 0.2.1 (`git log` shows the last change in 88d1fbc).

### 10. MinClientVersion ruling
`appsettings.json` `App:MinClientVersion` stays **0.1.2** (not raised). Why: `28_DATABASE_API_CHANGELOG.md` records every migration as additive and no gap-closure change removes or renames an endpoint or field. The device secret is verified when presented (transition mode, `Security.DeviceCredentialsEnforced=false` by default), so 0.2.x desktop and Android clients without the HTTP secret still connect. Cost: a 0.2.x client lacks the cash-received prompt (the server rejects a cash overpayment sent without a tendered amount, so the cashier gets an error on an overpay) and the UI fixes. Before enabling `DeviceCredentialsEnforced`, every terminal must run 0.3.0 (older builds send the secret only on the hub). Raise MinClientVersion to 0.3.0 only after all terminals are upgraded and the owner wants to force it.

### 11. NOT verified
- **Production (release-signed) APK**: needs the owner's keystore and password; the 0.3.0 APK is debug-signed (cannot upgrade a release-signed install, and must stay out of customer-facing `/updates`). SEC-013 stays BLOCKED.
- **Authenticode**: installers and executables are unsigned (SmartScreen warning).
- **Clean physical PC** and a real client laptop: sandbox only; **battery install on a real laptop** not done (the sandbox reports a battery, which reproduced the 0.2.0 failure class, but is not a laptop).
- **Upgrade from 0.2.x on a real machine** (and from a 0.2.x installation with data): not run for 0.3.0; migrations Phase32-Phase49 were proven only on a scratch copy.
- The client installer (0.3.0) was built and its metadata read, but never run; the desktop app and the APK were not launched from these exact files; no real phone, printer or Wi-Fi.
- The full test suite was not part of this build (`-SkipTests`); it is verified separately on the source.
- Sandbox scenarios other than a fresh install (see section 9).

### 11a. What 0.3.0 does not contain (added with the final results)
Built from `b5d554d` + `e40c17d`. Merged to main afterwards and therefore **not in the 0.3.0 files**: the duplicate realtime event fix (9d4f26d, RT-011: every event reaches a connection once; 0.3.0 still delivers an event twice to connections in several target groups), the lost-race chair names (f9d8d9b, FLR-022), and the CI-only fixes (CSV CRLF, SkiaSharp Linux natives, test serialisation, workflow typo; the first two only matter on a Linux server, the installer is Windows). The Windows and Android UI fixes (`fpg/uiwin`, `fpg/uiandroid`) and wave 2 were merged before b5d554d and are in 0.3.0 (the APK-level UI verification itself ran on a 0.2.1 debug build, not on the 0.3.0 APK). Rebuild from main before the next hand-off.
Verification state at the end of this effort (nothing here is new evidence beyond sections 9 and 11): installers and a debug-signed APK exist in `C:\a-personal\release-0.3.0` (SHA-256 in section 8: Server `1F8112561F6C...44321E`, Client `03C505DCAFC7...6C2775`, APK `854C0C5F07FD...93BE10B`); one fresh sandbox install Healthy. Production (release-signed) APK, Authenticode, a real PC, an upgrade of a real install and battery behaviour are NOT verified.

---

## 0.3.1 (release build, 2026-12-04) — SUPERSEDES 0.3.0

**0.3.0 is superseded and must not be distributed to clients.** It was built before two fixes that 0.3.1 contains: duplicate realtime event delivery (`9d4f26d`, each hub event now reaches a connection once) and the reservation race that names the chairs (`f9d8d9b`, FLR-022). Delete any 0.3.0 file already handed out.

### 12. What was built
Branch `release/0.3.1` (git worktree `C:\a-personal\Project\HotelPOS-rel031`), from `origin/main` `9f5c82c` (CI green) plus one commit, `2d35379`: `build/version.props` 0.3.0 -> 0.3.1 (the only source change). Built exactly as 0.3.0: `build\publish.ps1 -SkipTests` (the full suite is verified in CI on `9f5c82c`; it was not re-run here) and the APK via the `publish-android.ps1` publish arguments minus the keystore (`-p:ApplicationDisplayVersion=0.3.1 -p:ApplicationVersion=301 -p:AndroidPackageFormat=apk`), so the .NET Android toolchain signed it with its debug key. The release keystore and its password were not read or used. The vendor licence key was used only by `publish.ps1` to sign `updates\latest.json`, as in 0.3.0.
Files are outside the repo in `C:\a-personal\release-0.3.1\` (never committed).

| Artefact | Size | SHA-256 |
|---|---|---|
| `HotelPOS-Server-Setup-0.3.1.exe` | 169,235,597 | `A0DE7CD35C67EE8B35908907633A1B31819ECCEA524CA4DF3FE90E7C695AC302` |
| `HotelPOS-Client-Setup-0.3.1.exe` | 50,113,675 | `D11EF61AB36EC96ACCD5CD00D64960A718E8955C0718EF99FBF68FB21BFD4143` |
| `android\HotelPOS-Staff-0.3.1-debugsigned.apk` (`com.hotelpos.staff`, versionCode 301, minSdk 26, targetSdk 36) | 46,682,936 | `E76C8EBA8FCA6B2CB48FADE7CF5A910F6736A47A24094EC896DAD3E6D8B29029` |

Also there: `CLIENT-TEST-GUIDE.md` (0.3.1 wording, new "what is new" entries), `publish.log`, `android-publish.log`, `version.txt`, `sandbox\`.
Bundled: ASP.NET Core runtime 10.0.8, PostgreSQL 18.6, `vc_redist.x64.exe` 14.44.35211.0 (25,635,768 bytes, SHA-256 `CC0FF0EB1DC3F5188AE6300FAEF32BF5BEEBA4BDD6E8E445A9184072096B713B`).
`updates\latest.json` in the server installer: version 0.3.1, client installer SHA-256 as above, signed with the vendor key.

### 13. Verified
| Check | Result |
|---|---|
| vc_redist Authenticode | Status Valid, signer `CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US` |
| Version inside binaries | both setups ProductVersion 0.3.1; `server\HotelPOS.Api.exe` / `.dll` and `client\HotelPOS.Desktop.exe` FileVersion 0.3.1.0, ProductVersion 0.3.1 |
| APK (aapt2 / apksigner 37.0.0) | versionName 0.3.1, versionCode 301; signature v2 + v3 verify; one signer `CN=Android Debug, O=Android, C=US` (cert SHA-256 `bf059e09...dd4fa`, the same debug cert as 0.3.0); no `android:debuggable`; `usesCleartextTraffic=true` with a network-security-config; `allowBackup=false` |
| **Windows Sandbox, one clean install** (Windows 11 Enterprise 10.0.22621, battery present, no VC++ runtime, no PostgreSQL), 0.3.0 runner scripts with the version string changed | PASS: wizard finished, installer exit code 0; VC++ 14.44.35211 installed by Setup; `HotelPOSApi` and `HotelPOSDb` Running; cluster created (PG_VERSION, pg_control); PostgreSQL on 5432; `/health` **Healthy**; `/api/system/info` **apiVersion 0.3.1**, minClientVersion 0.1.2. Evidence: `evidence/fpg-release-0.3.1-sandbox/` |

MinClientVersion ruling unchanged from section 10: `App:MinClientVersion` stays 0.1.2 (the two fixes change no endpoint or field). Only the fresh-install scenario was run again; `server.iss` / `configure-server.ps1` are unchanged since 0.2.1.

### 14. NOT verified
- **Production (release-signed) APK**: needs the owner's keystore and password; this APK is debug-signed and must stay out of customer-facing `/updates`. SEC-013 stays BLOCKED.
- **Authenticode**: installers and executables are unsigned (SmartScreen warning).
- **Physical PCs and phones**: sandbox only; no real laptop, no battery install on a real laptop, no real phone, printer or Wi-Fi.
- **Upgrade from 0.2.x or 0.3.0 on a real machine** (with data).
- **The client installer** was built and its metadata read, but never run; the desktop app and the APK were not launched from these exact files.
- The full test suite was not part of this build (`-SkipTests`); sandbox scenarios other than a fresh install were not repeated.
