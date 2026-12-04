# 01 — Installation

For the technician setting up HotelPOS at a venue. Allow two hours for a first installation, including the
backup and restore rehearsal in [03](03-backup-and-recovery.md).

## 1. What goes where

| Machine | Runs | Notes |
|---|---|---|
| **Server PC** (one) | PostgreSQL, the HotelPOS API as a Windows Service | Always on, wired to the router, static IP |
| **Terminals** (waiter tablets, kitchen screens, billing counters, admin PC) | HotelPOS desktop app | Windows 10/11 x64, on the venue Wi-Fi / LAN |

The server PC may also be used as the admin or billing terminal.

## 2. Server PC requirements

- Windows 10/11 Pro or Windows Server 2019+, x64, 8 GB RAM, SSD with at least 20 GB free.
- A UPS is strongly recommended: a power cut during a write is the main risk to the database.
- Network profile set to **Private** (see [02](02-lan-and-firewall.md)).
- No .NET install is needed: the server and the app carry their own runtime. The bundled ASP.NET Core runtime must
  be 10.0.8 or later (.NET 10 LTS; .NET 8 left support on 2026-11-10); `version.txt` in the package names it, and
  the release build refuses anything older. Never install a package marked `NOT-FOR-RELEASE.txt`.

## 3. PostgreSQL

Since Phase 26 the server installer carries PostgreSQL: on a new server keep **Install the bundled PostgreSQL on this PC**
on the PostgreSQL page and skip this section. Setup creates the database cluster in `C:\ProgramData\HotelPOS\pg\data`,
the Windows service **HotelPOSDb** (local connections only) and a random superuser password, kept for the technician in
`C:\ProgramData\HotelPOS\pg\postgres-password.txt` (readable by Administrators only).

Only when a PostgreSQL server already runs for HotelPOS (this PC or another one) choose **Use an existing PostgreSQL
server**; then PostgreSQL 14 or later must be reachable, the role and database `hotelpos` are created by Setup from the
`postgres` superuser password, and the superuser is never needed again. The API never needs the superuser.

HotelPOS needs the PostgreSQL extension **`btree_gist`** (seat reservations cannot double-book a chair). It is part of
PostgreSQL's standard "contrib" files: the bundled PostgreSQL and the EDB installer include it. Setup creates it in the
`hotelpos` database as the `postgres` user (`new-database.ps1`) and checks again that the `hotelpos` role can create it
(it can on PostgreSQL 13 or later, because the database owner may create trusted extensions); when it cannot, Setup stops
with a message naming the extension. When you prepare the database by hand, run `CREATE EXTENSION IF NOT EXISTS btree_gist;`
once as `postgres` while connected to the `hotelpos` database. PostgreSQL 18 (the bundled version) is supported.

**Prerequisite handled by Setup (0.2.1):** PostgreSQL needs the Microsoft Visual C++ 2015-2022 x64 runtime. Setup bundles Microsoft's
`vc_redist.x64.exe` and, with the bundled PostgreSQL, runs it silently first when the PC has no runtime or one older than 14.38
(a "restart advised" result does not stop Setup). Nothing has to be installed by hand; see
[05](05-troubleshooting.md) if the database step still fails. If port 5432 is already used by another program, Setup moves the
bundled PostgreSQL to the next free port (5433 ...) and uses it in the connection string itself.

## 4. Install the server

1. Run `HotelPOS-Server-Setup-<version>.exe` as administrator.
2. **PostgreSQL** page: keep the bundled PostgreSQL (section 3). **Database** page: server `localhost`, port `5432`,
   database `hotelpos`, user `hotelpos`, and a password for that user (choose one on a new installation). API port: `5000`
   unless something else uses it. With an existing PostgreSQL a **Create the database** page follows: enter the `postgres`
   superuser password and Setup creates the role and database; leave it empty when they already exist (upgrade, or
   prepared by hand).
3. **Administrator** page: the first admin password. It is used once, when the admin account is created, and must
   be changed at the first sign-in. It is required on a new installation: there is no default password, and until
   it is changed the `admin` account can do nothing but sign in and change it.
4. **HTTPS certificate** page (Phase 20): leave both fields empty to create a LAN certificate automatically (a root CA
   "HotelPOS Root CA" plus a server certificate for this PC's name and addresses), or enter the path of your own `.pfx`
   file and its password. The root CA file for the devices is written to `C:\ProgramData\HotelPOS\Api\hotelpos-root-ca.cer`.
   When upgrading, empty keeps the current certificate.
5. Finish. The installer writes the settings, registers the **HotelPOSDb** (bundled PostgreSQL) and **HotelPOS API** services (start automatically,
   restarts itself after a failure), opens the firewall for the API ports (5000 and 5001) on Private networks, blocks PostgreSQL
   from the network, starts the service and waits until it reports healthy.
6. Check: open `http://localhost:5000/health` on the server. It should say `"status":"Healthy"`.

What the installer created:

| Path | Content |
|---|---|
| `C:\Program Files\HotelPOS\Server` | Program, `appsettings.Production.json` (database password and token key; readable by Administrators and the service only), `scripts\` |
| `C:\ProgramData\HotelPOS\Api\logs` | API logs, 30 days |
| `C:\ProgramData\HotelPOS\Api\media` | Menu pictures |
| `C:\ProgramData\HotelPOS\Backups` | Daily backups |

If the installer reports that the service could not be configured, run
`C:\Program Files\HotelPOS\Server\scripts\configure-server.ps1` in an elevated PowerShell: it prints the reason.
The same script is how you change the database password later (`-DbPassword`).

## 5. Install the terminals

Run `HotelPOS-Client-Setup-<version>.exe` as administrator on each terminal. To roll out many terminals without
typing the address on each, pass the server address (and, for HTTPS, the certificate):

```powershell
HotelPOS-Client-Setup-0.1.0.exe /VERYSILENT /SUPPRESSMSGBOXES /API=http://192.168.1.100:5000
```

On first start the app asks for the server address (pre-filled with `/API=`) and a **terminal name** such as
`WAITER-01`, `KITCHEN-01`, `BILLING-01`, and its type. Kitchen screens can be bound to a preparation station later
in **Administration → Devices**.

## 5a. Phones and tablets (HotelPOS Staff Android app)

Waiters and kitchen staff on Android phones and tablets use the **HotelPOS Staff** app (there is no browser client or
PWA any more). Per device:

1. Install the APK from `http(s)://<server>/updates/` (see [09](09-android-app.md)). On HTTPS, first install the root CA
   certificate the installer created (`hotelpos-root-ca.cer`, [02 § 5](02-lan-and-firewall.md)).
2. Enter the server address on the first screen, then sign in and choose **Waiter** or **Kitchen** for the device; it
   registers itself and appears under Administration → Devices, where it can be renamed or deactivated.
3. Kitchen tablets: pick the preparation station on the *Station* tab once; only that station's tickets are shown.
4. Printing stays on the Windows PCs: the kitchen PC prints the KOTs, the billing PC the invoices.

## 6. First sign-in and setup

1. On the admin terminal sign in as `admin` with the installer's password and set a new one.
2. **Restaurant Settings**: name, address, GSTIN, invoice prefix, business-day start time.
3. **Users**: one account per person (never shared). **Sections & Tables**, **Menu**, **Discounts & Payments**.
4. **Backup**: check the folder and time; press **BACKUP NOW** once and confirm it shows OK.
5. Walk through [07 — Go-live checklist](07-go-live-checklist.md).
