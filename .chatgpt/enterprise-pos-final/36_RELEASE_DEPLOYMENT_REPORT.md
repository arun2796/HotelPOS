# 36 Release Deployment Report (installers 0.2.0 / 0.2.1, Android APK 0.2.0)

Reconciled 2026-12-04 from `evidence/p21-win-notes.md`, `evidence/p21-android-notes.md`, `evidence/p21-sandbox-0.2.1/` and `evidence/fpg-migration-notes.md`. Binaries are NOT in git (kept under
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

## 2. Important: what the installers do NOT contain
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
| Full regression on the release commit | green on 221e23b (5 suites); NOT re-run after wave 2 (pending) |
| Release builds from the release commit | NOT DONE (current installers predate wave 1); pending: release builds |
| Windows installers generated and verified | generated (unsigned); clean-PC verified in a sandbox only, not on a real PC |
| Signed APK | NOT DONE (needs the owner's keystore) |
| Real Android devices, physical thermal printers, multi-device operation | NOT DONE |
| Backup + restore, migrations | restore proven on a scratch copy; Windows service upgrade path partly in the sandbox; real client data NOT DONE |
| Owner UAT approval | NOT DONE (35) |

## 7. Decisions the owner still has to take
Run the clean-PC sheet (docs/ops/10, adapted: PostgreSQL is bundled) before the next client file hand-off; buy or skip Authenticode signing; trial length vs a signed licence; clear `Seed.AdminPassword` after first start;
let the installer set the Wi-Fi profile to Private or keep warning; provide the release keystore; run the migrations on a copy of the client's real data before any real venue upgrade.
