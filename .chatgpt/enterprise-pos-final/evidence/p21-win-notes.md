# Phase 21 (Windows packaging) notes, version 0.2.0

Branch `feature/p21-win` (from 5cfe08e). Scope after the owner's change: BUILD the 0.2.0 Windows installers and review
what the client receives. Binaries are NOT committed.

## 1. What was built

`Restaurant_Pos\build\publish.ps1 -SkipTests` (full suite was green on the same code at 84b703b: 562 passed; 5cfe08e only
bumped the version, and this phase changed two PowerShell scripts and one doc). Build log: `C:\a-personal\release-0.2.0\publish.log`.
Bundled ASP.NET Core runtime 10.0.8 (meets the 10.0.8 minimum), PostgreSQL 18.6 bundled (`server\pgsql`, includes
`btree_gist`), self-contained win-x64, no `appsettings.Development.json`, no `NOT-FOR-RELEASE.txt`.

Output folder (copies, outside tracked source): `C:\a-personal\release-0.2.0\`
(originals: `Restaurant_Pos\artifacts\installers\`, gitignored; publish folder `artifacts\publish\0.2.0\`, 2627 files, 593 MB).

| File | Bytes | SHA-256 |
|---|---|---|
| HotelPOS-Server-Setup-0.2.0.exe | 145,476,624 | A7F9C2E456D3474627BCA45B8489668A01BFF58041AAE3D37E681F62604A1A89 |
| HotelPOS-Client-Setup-0.2.0.exe | 50,108,418 | 31EEF673D9FE1570C514A0556746B76537D4ADA22102924E08FCEC6D9B79E523 |

`updates\latest.json` (inside the server installer) is signed with the vendor key and names the client installer above.
The installers are unsigned (no Authenticode certificate): Windows SmartScreen will warn ("More info", "Run anyway").

## 2. Verified, and how

Disclosure: the owner's "build only" instruction reached me AFTER two checks had already run. They are reported here
for what they are; nothing further was run once the message arrived, and everything created was removed.

- Read: `Phase40_ReservationChairs` runs `CREATE EXTENSION IF NOT EXISTS btree_gist;`. The extension is TRUSTED on
  PostgreSQL 13+, so the owner of the database may create it. The installer creates the database `OWNER hotelpos`
  (`new-database.ps1`), the API connects as `hotelpos`, never as `postgres`. Bundled PostgreSQL 18.6 contains
  `lib\btree_gist.dll` and `share\extension\btree_gist.control` (checked in the publish folder).
- Ran before the scope change (local PostgreSQL 18.6, throwaway database and non-superuser role, both dropped; the
  owner's databases were not touched; the other agent's `hotelpos_p21_android` database was left alone): the PUBLISHED
  0.2.0 `HotelPOS.Api.exe` started against an empty database owned by a non-superuser role created all 42 migrations
  through Phase49 (including the `btree_gist` extension, owned by that role, and the exclusion constraint
  `EX_ReservationChairs_ChairId_Window`), `/health` Healthy, `/api/system/info` reported apiVersion 0.2.0 with the signed
  client-update entry, admin login worked with `mustChangePassword=true`. A non-owner role gets
  "permission denied to create extension" (so the owner path matters, and the new installer check catches the rest).
  The edited `new-database.ps1` extension step ran successfully against a throwaway database.
- Ran before the scope change (Windows Sandbox, a clean Windows 11, no PostgreSQL, no .NET): the 0.1.2 server installer
  driven through its wizard installed, started both services, health Healthy, admin login with forced password change,
  sample data loaded, 28 migrations. The 0.2.0 upgrade-over-0.1.2 install in the same sandbox was STARTED and then
  stopped on the scope change, so its result is unknown. A silent (`/VERYSILENT`) SERVER install does not work on a new
  installation: the wizard validates the database and admin password fields even silently and aborts (exit code 1);
  the client installer's `/VERYSILENT /API=` is separate. Use the wizard.
- Parse-checked the two edited scripts (0 errors); `configure-server.ps1`'s new check has NOT been executed.

## 3. NOT verified (be explicit)

- The 0.2.0 server installer on a clean machine, start to finish (the wizard, the new `configure-server.ps1`
  btree_gist check, service start-up, firewall rules, LAN certificate): not run.
- Upgrade from 0.1.2 to 0.2.0 on a database with data; migrations Phase37-49 backfills on a COPY of real data
  (only ever run on empty or sample data); `Cash.AttributionCutoverUtc` set to the deploy time.
- The desktop client installer and the desktop app launching on a clean PC; any printer; the phone on Wi-Fi; HTTPS
  from the phone; the Android APK (separate agent).
- Test suite was not re-run for this build (`-SkipTests`).
- docs/ops/10 (clean-VM sheet) still describes installing PostgreSQL 16 by hand; since Phase 26 the server installer
  carries PostgreSQL, so section 1 of that sheet is not needed for the bundled option.

## 4. Production-safety review of what the client receives

OK (read in `configure-server.ps1`, `server.iss`, `appsettings.Production.template.json`, `DbSeeder`, `LicenseEvaluator`):

- JWT key: generated per install (48 random bytes, base64) and kept on re-run; the API refuses a missing, short,
  placeholder or development key at start (`JwtOptions.SigningKeyProblem`). No shared secret ships.
- Admin: the installer demands a first password (no default; the API refuses to create the account without one);
  the account is created with `mustChangePassword: true`.
- Settings file: ACL Administrators + SYSTEM only. Database password for the app role is chosen in the wizard; the
  bundled PostgreSQL superuser password is generated and kept in `ProgramData\HotelPOS\pg\postgres-password.txt`
  (Administrators/SYSTEM only). PostgreSQL listens on localhost only; port 5432 is blocked in the firewall.
- Licence for a test: a new server starts a 7-day trial allowing 10 terminals (`LicenseLimits`), so 3+ devices are fine.
- Backups: scheduler on by default, folder `C:\ProgramData\HotelPOS\Backups`, `pg_dump` taken from the bundled
  PostgreSQL (`Backup.PgBinPath` written by the script).
- Service `HotelPOSApi`: automatic start, restart on failure (5 s, 15 s, 60 s), start-up waits up to 120 s for
  PostgreSQL. `HotelPOSDb` (bundled PostgreSQL) automatic with the same recovery. Uninstall keeps data.
- Ports: HTTP 5000 (terminals, Android) and HTTPS 5001 (phones/PWA, LAN certificate); both opened by
  `create-firewall-rule.ps1` (netsh fallback), **Private network profile only**.

Defect fixed (minimal, in this build):
- btree_gist was an unstated prerequisite and a failure would only show as a service that keeps restarting.
  `new-database.ps1` now creates the extension as the superuser (idempotent) and fails with a clear message naming
  the extension and the remedy; `configure-server.ps1` now checks, as the `hotelpos` role, that the extension can be
  created and stops with a clear "ERROR:" line the installer dialog shows. `docs/ops/01-installation.md` documents it
  and that PostgreSQL 18 is supported.

Left as is (list for the owner):
- `Seed.AdminPassword` stays in `appsettings.Production.json` in plain text after the admin exists (file is
  Administrators/SYSTEM only). Recommend clearing it after first start.
- Trial is 7 days from the first start. A longer client test needs a vendor-signed licence key (docs/ops/08) or a rebuilt trial length.
- The LAN certificate lists the host name and the IP addresses present at install time. If the laptop's Wi-Fi address
  changes (DHCP), HTTPS to that address fails until `new-lan-certificate.ps1` is re-run; give the laptop a fixed or reserved address.
- The firewall rule is Private-only. A home/guest Wi-Fi is often "Public": then the phone cannot reach port 5000/5001
  although the laptop itself works. The script only warns. Fix: `Get-NetConnectionProfile` then
  `Set-NetConnectionProfile -InterfaceIndex <n> -NetworkCategory Private` (elevated).
- Unsigned installers (SmartScreen warning).
- No silent new-server install (see section 2).
- Android app and 0.1.2 -> 0.2.0 compatibility: `App:MinClientVersion` is 0.1.2, so 0.1.2 terminals still connect.

## 5. Install steps for the client (laptop = server + desktop; phone on the same Wi-Fi)

1. Windows 10/11 x64, administrator rights, 4 GB RAM, 2 GB free disk. Nothing else needs installing (PostgreSQL and the
   runtime are inside the installer). Set the Wi-Fi network to **Private** (Settings > Network > the connection).
2. Run `HotelPOS-Server-Setup-0.2.0.exe` as administrator (SmartScreen: More info > Run anyway). Keep the PostgreSQL
   option "Install the bundled PostgreSQL". Database page: leave Server/Port/Database/User, choose a database password,
   keep API port 5000. Administrator page: choose the first admin password. HTTPS page: leave both empty. Install;
   wait until it says it finished without an error box (about 2 minutes).
3. Open `http://localhost:5000/health`: it must say Healthy.
4. Run `HotelPOS-Client-Setup-0.2.0.exe`, start HotelPOS, server address `http://localhost:5000`, name the terminal
   (for example ADMIN-01), type Admin. Sign in as `admin` with the password from step 2 and set a new password when asked.
5. Optional sample menu and tables: `C:\Program Files\HotelPOS\Server\scripts\Load-Sample-Data.cmd`.
6. Phone: join the same Wi-Fi, open `http://<laptop IP>:5000` (find the IP with `ipconfig`) or install the Android
   app and enter that address. If the phone cannot connect, see the Public network note above.
7. Trial runs 7 days from the first start; backups go to `C:\ProgramData\HotelPOS\Backups`.

## 6. Questions and decisions for the owner

1. Run the clean-PC test (docs/ops/10, adapt section 1: bundled PostgreSQL) before the client gets the files, or accept the risk?
2. Trial length 7 days enough, or issue a vendor-signed licence for the client?
3. Authenticode-sign the installers (certificate needed) to avoid the SmartScreen warning?
4. Clear `Seed.AdminPassword` from the settings file after first start (small code change)?
5. Run Phase37-49 migrations on a copy of the client's or the owner's real data before any real venue upgrade.
6. Should the installer set the Wi-Fi profile to Private itself, or keep warning only?


---

# 0.2.1 fix (installer hardening after two client failures)

Branch `fix/installer-vcredist-wt` (from main 37dc827), built with `Restaurant_Pos\build\publish.ps1 -SkipTests`
(log `C:\a-personal\release-0.2.1\publish.log`). Copies in `C:\a-personal\release-0.2.1\` (binaries not committed).

| File | Bytes | SHA-256 |
|---|---|---|
| HotelPOS-Server-Setup-0.2.1.exe | 169,240,996 | B8D27575F82F3BA406B34FAA90382349C6064A68E771C9875A63781CC10432B3 |
| HotelPOS-Client-Setup-0.2.1.exe | 50,111,880 | 280ED4334704872C082727958A0EF0F4D51DB775C59476C258D342D7803D2A47 |

Bundled `vc_redist.x64.exe` 14.44.35211.0 (downloaded from https://aka.ms/vs/17/release/vc_redist.x64.exe into the gitignored
`artifacts\cache`): Get-AuthenticodeSignature = Valid, signer CN=Microsoft Corporation (Redmond, WA),
SHA-256 CC0FF0EB1DC3F5188AE6300FAEF32BF5BEEBA4BDD6E8E445A9184072096B713B. The Android APK is unchanged (0.2.0 APK, server
`MinClientVersion` still 0.1.2 <= 0.2.0).

## What was found and fixed

- **Error A ("initdb wrote nothing", Task: Queued). Probable root cause found and reproduced:** initdb must not run as
  administrator, so Setup runs it as NETWORK SERVICE through a one-off scheduled task made with plain `schtasks /Create`.
  Such a task does not start while the PC runs on battery, and 0.2.0 only waited while the task state was "Running": on an
  unplugged laptop the task stayed Queued and Setup reported "initdb wrote nothing". Windows Sandbox reports a battery
  (PowerLineStatus Offline) and reproduced exactly this message with the 0.2.1 build that still used `schtasks /Create`
  (`before-fix-queued-failure.txt`). Fix: the task is registered from XML (battery/idle restrictions off, 15 min limit),
  Setup waits for initdb's own end marker, and when Task Scheduler has not started it within 60 s it runs initdb directly.
  **The missing Visual C++ runtime was NOT the reproduced cause:** `pgsql\bin` carries its own vcruntime140/msvcp140 DLLs,
  and the 0.2.0 installer completed on a clean Windows 11 without the runtime (sandbox run 1, health Healthy). The runtime
  step is kept as a safeguard (installed silently only when HKLM ...\VC\Runtimes\x64 is missing or Bld < 38).
- **Error B (HotelPOSDb did not start):** cause on the client's Windows 10 laptop is unknown (not reproduced). Candidates now
  handled: half-created cluster (cleaned before initdb, never a complete cluster), another listener on 5432 (next free port
  written to postgresql.conf and the connection string), data-dir ACL (NETWORK SERVICE Modify re-applied), 60 s start wait,
  and the error text now carries the last 8 lines of the newest PostgreSQL log, the Windows error and the likely causes.
- **Other defects found by the sandbox and fixed:** (1) running Setup over a running installation failed with
  "DeleteFile failed; code 5" (clrjit.dll in use): Setup now stops HotelPOSApi and HotelPOSDb first (`PrepareToInstall`);
  (2) a re-run with the password fields empty stopped with "A password for the HotelPOS database role is needed together
  with the postgres password": the postgres password is now read only when `-DbPassword` is given; (3) `schtasks` stderr
  under `$ErrorActionPreference='Stop'` turned a task failure into a script error: the task block runs with Continue.

## Windows Sandbox results (clean Windows 11 Enterprise 10.0.22621, no VC++ runtime, battery present), final 0.2.1 build

Evidence: `evidence\p21-sandbox-0.2.1\` (run.log, configure-server logs, pg logs, end screenshots, the driver scripts).

| Check | Result |
|---|---|
| (i) fresh install: runtime installed (Bld 35211), cluster created, HotelPOSDb Running, API Running, /health Healthy, /api/system/info apiVersion 0.2.1 | PASS |
| (ii) second Setup run over the first (fields empty): services stopped and replaced, cluster reused, Healthy, 0.2.1 | PASS (after fixing two defects above; first attempts failed) |
| (iii) leftover folder with junk.txt + PG_VERSION, no pg_control: removed, new cluster, Healthy | PASS |
| (iv) TCP 5432 held by another program: bundled PostgreSQL on 5433, postgresql.conf and connection string both 5433, Healthy | PASS |
| (v) direct-initdb fallback (HOTELPOS_INITDB_DIRECT=1) | NOT VERIFIED (stopped on the owner's wrap-up; boxes.txt shows message boxes appeared; result unknown) |
| 0.2.0 installer on the same clean sandbox | installed fine (so the runtime is not the usual cause) |

Not verified: a real Windows 10 laptop on battery with antivirus; the client's exact error B; the 60 s fallback to a
direct initdb; the full test suite (not re-run, `-SkipTests`); the 0.2.1 client installer was only built, not run; the
installers are unsigned.

Owner decisions: (1) accept that the VC++ runtime is a safeguard and not the proven cause of A; (2) have the client retry on
the 0.2.1 installer, plugged in and unplugged, and send `configure-server.log` plus the newest `pg\data\log` file if B recurs;
(3) test the direct-initdb fallback by hand if wanted (`$env:HOTELPOS_INITDB_DIRECT='1'` then the wizard).
