# 05 — Troubleshooting

Start with two checks: `http://<server>:5000/health` from the terminal's browser, and the server log
(**Administration → Server**, or `C:\ProgramData\HotelPOS\Api\logs\api-<date>.log` on the server).

| Symptom | Likely cause | What to do |
|---|---|---|
| Installer ends with "The service could not be configured (code 1)" | PostgreSQL not installed or not running, or the `hotelpos` role/database were not created before the installer ran ([01 § 3](01-installation.md)), or a wrong database password | Read `C:\Program Files\HotelPOS\Server\configure-server.log` (the dialog shows its last line). Create the role and database in psql, then run `scripts\configure-server.ps1 -DbPassword '…' -AdminPassword '…'` in an elevated PowerShell; it ends with "Server is up: Healthy". |
| Every terminal shows 🔴 Disconnected | Server off, service stopped, or network down | On the server: `Get-Service HotelPOSApi`; start it. If it stops again, read the log. Check the server's cable/IP. |
| One terminal 🔴, others fine | That terminal's Wi-Fi, or a wrong server address | Check Wi-Fi; Administration → This Terminal shows the address; `Test-NetConnection <server> -Port 5000`. |
| Service starts and stops; log says "cannot start: Cannot connect to the database" | PostgreSQL not running, or wrong password in settings | `Get-Service postgresql*`; start it. After a password change run `configure-server.ps1 -DbPassword`. The service retries by itself after a power cut. |
| Log says "needs N migration(s) but Database:AutoMigrate is false" | AutoMigrate turned off by hand | Take a backup, set `"AutoMigrate": true` in `appsettings.Production.json`, restart. |
| `/health` says **Degraded**, `problems.disk` | Less than 2 GB free on a drive with logs, pictures or backups | Free space; move the backup folder to a larger drive (Backup screen); reduce "Keep for". |
| Backup screen shows a red failure banner | `pg_dump` not found, folder not writable, disk full, database unreachable | The banner and the log name the reason. `pg_dump` not found: set `"Backup": { "PgBinPath": "C:\\Program Files\\PostgreSQL\\16\\bin" }` in `appsettings.Production.json`. |
| "Update required" on a terminal | The server was upgraded | Install the matching client ([04](04-upgrade.md)). |
| Sign-in says the account is locked | 5 wrong passwords (also wrong manager passwords in approvals) | Wait 15 minutes, or an admin unlocks it in Users. |
| "Too many attempts. Try again later." | Rate limit on sign-in / approvals | Wait one minute. |
| A terminal is signed out with "This terminal has been disabled" | An admin deactivated the device | Administration → Devices → Activate, if intended. |
| Waiters cannot see a screen they need | Role permissions changed | Administration → Roles & Permissions; changes reach signed-in users within the hour (next session renewal) or at once with "force re-login". |
| Prints do not come out | Printer off/out of paper, or wrong printer on that terminal | Status bar shows print failures with Retry; Administration → Printers on that terminal. |
| Browser says "Your connection is not private" / certificate error on `https://<server>:5001` | The root CA is not installed on that device, the address used is not in the certificate (name or IP changed), or the certificate expired (2 years) | Install `hotelpos-root-ca.cer` ([02 § 5](02-lan-and-firewall.md)). If the server's name or IP changed, or the certificate expired, run `new-lan-certificate.ps1` again with the current names and `configure-server.ps1 -CertificatePath <hotelpos.pfx> -CertificatePassword <password>`, then restart the service. |
| Service will not start after installing; log mentions the certificate | The `.pfx` path or password in `appsettings.Production.json` is wrong or the file was moved | Re-run `configure-server.ps1 -CertificatePath … -CertificatePassword …` (or without them to create a new LAN certificate). |
| Times on bills are wrong | Server clock or time zone | Set the server's time zone and enable internet time; restart the service. |

## Installer errors with the bundled PostgreSQL (0.2.1 and later)

Both errors below stop Setup at its last step. The files are installed; only the database and service step failed. Fix the
cause, then run the configuration again (elevated PowerShell, from `C:\Program Files\HotelPOS\Server`):

```powershell
.\scripts\configure-server.ps1 -BundledPostgres -DbPassword '<password you chose>' -AdminPassword '<first admin password>'
```

It ends with `Server is up: Healthy`. Re-running is safe: it first empties `C:\ProgramData\HotelPOS\pg\data` when that folder
holds only the leftovers of a failed attempt (no `PG_VERSION` together with `global\pg_control`), and it never touches a
complete cluster (it reuses it). Every run writes `configure-server.log` next to the program; the newest PostgreSQL log is in
`C:\ProgramData\HotelPOS\pg\data\log`.

**"initdb did not create the database cluster. initdb wrote nothing ..."** (Task: Status: Queued / Ready)

| Cause | Fix |
|---|---|
| The Microsoft Visual C++ 2015-2022 x64 runtime is missing (initdb exit code `0xC0000135` / `-1073741515`, prints nothing). 0.2.0 neither installed nor checked it. (The bundled `pgsql\bin` carries its own copies of the runtime DLLs, and 0.2.0 ran on a clean Windows 11 without the runtime installed, so this is a safeguard rather than the usual cause.) | 0.2.1 Setup installs it silently when missing (or older than 14.38). By hand: install `https://aka.ms/vs/17/release/vc_redist.x64.exe`, then re-run `configure-server.ps1`. The script now checks `initdb --version` first and says so. |
| **The one-off Task Scheduler task never started ("Task: Status: Queued").** initdb must not run as administrator, so Setup runs it as NETWORK SERVICE through a one-off scheduled task. 0.2.0 made that task with plain `schtasks /Create`, whose default is "do not start on battery power": on a **laptop that is not plugged in** the task stays Queued for ever and initdb never starts (reproduced in Windows Sandbox, which reports a battery). Antivirus scanning the new files can also delay it. | 0.2.1 registers the task from XML with battery and idle restrictions off, waits for initdb's own end marker (up to 6 minutes) and reports initdb's exit code. If Task Scheduler has not started it within 60 s, Setup runs initdb directly (initdb drops administrator rights itself) and re-applies the NETWORK SERVICE folder rights. By hand on 0.2.0: plug the laptop in and re-run. If it still fails, read `C:\ProgramData\HotelPOS\pg\initdb.log`. |
| A leftover half-created cluster from an earlier attempt (initdb refuses a non-empty folder) | 0.2.1 cleans it itself. In 0.2.0: stop `HotelPOSDb` if it exists and delete the **contents of `C:\ProgramData\HotelPOS\pg\data`** (only on a new test installation with no data), then re-run. |

**"The bundled PostgreSQL service HotelPOSDb did not start (see C:\ProgramData\HotelPOS\pg\data\log)"**

0.2.1 shows the last 8 lines of the newest PostgreSQL log, the Windows error text and the likely causes in the dialog. It waits up to 60 s.

| Cause | How to see it | Fix |
|---|---|---|
| Another PostgreSQL (or program) already listens on TCP 5432 | `Get-NetTCPConnection -LocalPort 5432 -State Listen`; the log says "could not bind IPv4 address ... Address already in use" | 0.2.1 picks the next free port (5433 ...) for the bundled PostgreSQL and writes it to `postgresql.conf` and the HotelPOS connection string; `configure-server.log` says "will use port N instead". By hand: stop the other service, or re-run the script. |
| Half-created cluster from an earlier failed attempt | no `global\pg_control` in the data folder; log says "not a valid data directory" | Re-run `configure-server.ps1` (0.2.1 cleans the folder first). |
| Visual C++ runtime missing | Application event log, source PostgreSQL or Service Control Manager error 1053/1067; `pgsql\bin\postgres.exe --version` prints nothing | Install the runtime (link above), re-run. |
| Folder permissions: the service account NETWORK SERVICE cannot write `C:\ProgramData\HotelPOS\pg` | log: "could not create lock file / Permission denied" | 0.2.1 re-applies Modify rights for NETWORK SERVICE (by SID) on every run. By hand: `icacls C:\ProgramData\HotelPOS\pg /grant "*S-1-5-20:(OI)(CI)M" /T`. |
| `HotelPOSDb` was registered by an older install in another folder | `sc.exe qc HotelPOSDb` shows another path | 0.2.1 registers it again for the current install. |
| Antivirus blocks `pgsql\bin\postgres.exe` | the security product's log | Allow the folder `C:\Program Files\HotelPOS\Server\pgsql`. |

Running Setup again over an existing installation (0.2.1 and later) stops `HotelPOSApi` and `HotelPOSDb` first and may be run with the password fields empty to keep the existing role and settings. (0.2.0 stopped with "DeleteFile failed; code 5": stop both services by hand first.)

Send us `configure-server.log` and the newest file in `C:\ProgramData\HotelPOS\pg\data\log` if it still fails (they hold no passwords).

## Collecting information for support

1. **Administration → Server**: errors only, copy the newest entries.
2. Terminal log: `%LocalAppData%\HotelPOS\logs\desktop-<date>.log` on the affected terminal.
3. The version: bottom-right of the app, and `C:\Program Files\HotelPOS\Server\version.txt`.
4. The correlation id shown in an error toast links the terminal's error to the server log entry.
