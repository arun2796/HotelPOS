# 09 — HotelPOS Staff: the Android app for waiters and the kitchen

The Android app (there is no browser client) shows these screens:
Tables, Table details, Order builder and My orders for waiters; Station, Kitchen Display and Completed for the kitchen.
Use the app when staff should have an icon and a full-screen experience without certificates, or when the phones are
the restaurant's own. Cashiers, managers and administrators keep the Windows client.

## 1. What the app needs

- Android 8.0 or newer (phones and tablets).
- The HotelPOS server on the same Wi-Fi. The server offers `http://<server>:5000` and, since Phase 20, `https://<server>:5001`; HTTPS works when the
  root CA (`hotelpos-root-ca.cer`) is embedded in the app build ([02 § 5](02-lan-and-firewall.md)); a release APK no longer trusts CAs installed on the phone (Phase 12, SEC-011). Plain HTTP on the LAN is a documented exception ([02 § 6](02-lan-and-firewall.md)).
- Nothing else: no store account, no internet.

## 2. Install

1. Get `HotelPOS-Staff.apk`: from the server (`http://<server>:5000/updates/HotelPOS-Staff.apk` in the phone's
   browser), or copy it by USB / share from the admin PC (`artifacts\android\<version>\`).
2. Open the file. Android asks once to allow installs from this source (browser or Files app): allow it.
3. Open **HotelPOS Staff**. The first screen asks for the **server address**: enter `http://192.168.1.100:5000`
   (your server's address and port), tap **Test connection** until it says "Connected to <restaurant>", then **Save**.
4. Sign in. Choose **Waiter** or **Kitchen** for this device; it registers itself as `APP-WAITER-xxxxxx` or
   `APP-KITCHEN-xxxxxx` and appears under Administration → Devices on the Windows client, where it can be renamed
   or deactivated. Kitchen tablets then choose their station on the *Station* tab.

The app stays signed in across restarts (the sign-in is kept in the phone's secure storage) until the user signs out,
an administrator deactivates the device, or the session is revoked ("Force re-login" on a role change).

## 3. Update

Install the newer `HotelPOS-Staff.apk` over the old one (same steps as § 2). Settings, the server address and the
sign-in survive. The version is shown on the Server page and under Administration → Devices.

## 4. Build a release (admin PC)

Once: `.\build\install-android-tools.ps1` (installs the .NET Android workload, OpenJDK 17 and the Android SDK).

Each release: `.\build\publish-android.ps1 -UpdatesFolder 'C:\ProgramData\HotelPOS\Api\updates'`
- creates the signing keystore the first time at `%USERPROFILE%\.hotelpos-vendor\android-release.keystore`
  (**back it up with the licence private key**; without it existing installs cannot be updated in place);
- writes `artifacts\android\<version>\HotelPOS-Staff-<version>.apk` and copies it to the server's `/updates` folder.

## 4a. Alerts while the app is off the screen

While a user is signed in, the app keeps listening for orders in the background and shows a quiet "HotelPOS Staff is
listening for orders" entry in the notification shade. A new order, a ready order, a delay or a bill request then
arrives as a normal phone notification, with its own sound, even on the lock screen or while another app is in
front; tapping it opens the right page. Signing out stops the listening and clears the notifications: a signed-out
phone belongs to nobody and stays quiet.

At the first sign-in the phone asks to allow notifications (say **Allow**) and, on most phones, whether to stop
optimising the app's battery use (say **Allow** again; without it some phones stop the app after a few minutes in
the background). Xiaomi, Oppo, Vivo and Realme phones also need **Autostart** / "Allow background activity" for
HotelPOS Staff in their own battery settings. Each event's sound can be switched off per device under Settings →
Notifications on this device.

## 5. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| No alerts when the phone is locked or another app is in front | Notifications were refused at the first sign-in (phone Settings → Apps → HotelPOS Staff → Notifications), or the phone's battery saver stopped the app (Settings → Battery → HotelPOS Staff → Unrestricted; on Xiaomi/Oppo/Vivo also Autostart). Nobody signed in on that phone means no alerts, by design. |
| "No HotelPOS server answered at that address" | Wrong address or port, phone on guest Wi-Fi, or port 5000 blocked: on the server PC the Wi-Fi/LAN profile must be **Private** (the firewall rule does not apply to Public networks) — [02 § 1–2](02-lan-and-firewall.md). Try the same address in the phone's browser. |
| HTTPS address refused | The release app does not trust a CA installed on the phone: use the HTTP address, or build the APK with the root CA embedded; or the certificate does not name the address used ([02 § 5](02-lan-and-firewall.md)). |
| "This licence covers N terminals and M are registered" | Every app install and browser profile is a terminal. Deactivate unused ones under Administration → Devices, or extend the licence. |
| "This device was deactivated by an administrator" | Re-activate it under Administration → Devices. |
| Pictures missing on the Order builder | The item has no picture, or the server address changed: open Server settings on the sign-in screen and test again. |
| Ticket did not arrive on the kitchen tablet | Check the tablet's station (*Station* tab) and the connection pill at the top (Connected / Reconnecting / Offline). |
