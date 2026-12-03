# 13 - Signing-key rotation runbook (SEC-010)

**Status: PREPARED, NOT EXECUTED. Do not rotate without the owner's explicit approval.** This is a procedure for the
owner or an administrator. Nothing in the code base rotates a key; no key or secret appears in this file.

## Why this exists

`.tokcache.json` (cached sign-in sessions of a developer machine: access tokens, user names, device ids; no refresh tokens)
was committed once (`eb7d866`, 2026-11-24) and removed (`4917f86`), but it is still in the history of several branches. Its
tokens expired within 60 minutes of being issued. They are harmless **unless the key that signed them is still in use**: an
attacker who also knew that key could mint tokens. The CI guard (`.github/workflows/ci.yml`, "no tracked credential stores")
stops it being added again. This runbook covers the two follow-ups: confirm or rotate the JWT signing key, and (optionally)
purge the history.

## 0. Decide first (owner)

| Question | If yes | If no |
|---|---|---|
| Was the machine that produced `.tokcache.json` ever pointed at a **production** server? | Rotate (section 2). | Rotation is optional; do section 1 and stop. |
| Is the repository, or any fork, public or shared outside the team? | Rotate and purge history (sections 2 and 3). | Purge is optional. |
| Is a busy service hour about to start? | Wait for a quiet time (section 2 step 1). | - |

## 1. Confirm what the key protects

- Production key: `Jwt:SigningKey` in `C:\Program Files\HotelPOS\Server\appsettings.Production.json`, generated per installation by
  `scripts\configure-server.ps1` (48 random bytes, base64). The development key in `appsettings.Development.json` is public and
  is refused outside Development, so tokens in the cache signed with it cannot be used against a production server.
- Check which key signed the cached tokens: decode one token header/payload (base64) and look at `iss`/`aud`; they are
  `HotelPOS` / `HotelPOS.Clients` for every environment, so the issuer does not tell. Ask the person whose machine it was which
  server it used. When in doubt, rotate.

## 2. Rotate the production signing key

**What happens when the key changes.** Access tokens (60 minutes) signed with the old key stop validating at once. Refresh tokens
are random values stored hashed in the database, not JWTs, so they stay valid: every terminal's next API call answers 401, the
client refreshes silently and gets a token signed with the new key. Staff see at most a short reconnect; hub connections
reconnect. In-memory approval tokens (2 minutes) are lost, so a manager approval in progress must be repeated. Device secrets,
passwords and the database are not affected.

1. Pick a quiet time and tell the floor staff there may be a brief reconnect. Make sure nobody is in the middle of a payment.
2. Back up the configuration: copy `appsettings.Production.json` to a safe place (it holds the database password, so keep the copy
   as protected as the original). Also take a database backup (`docs/ops/03-backup-and-recovery.md`).
3. Generate a new key (PowerShell, on the server; do not paste it anywhere else):

   ```powershell
   $bytes = New-Object byte[] 48
   [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
   [Convert]::ToBase64String($bytes)
   ```

4. Put the value in `Jwt:SigningKey` of `appsettings.Production.json` (or run `scripts\configure-server.ps1` after clearing the
   key: it generates one when the stored value is missing or a `<...>` placeholder).
5. Restart the **HotelPOS API** service.
6. Verify: the service starts (a key shorter than 32 characters or a placeholder is refused at start-up and logged);
   `GET /api/system/info` answers; sign in on one terminal; check that an already signed-in terminal recovers on its own within a
   minute. Sign-ins and refreshes appear in Administration → Audit.
7. Revoke every session if the old key may have been used by an attacker: Administration → Users → "Sign out everywhere" for each
   user (or `UPDATE "RefreshTokens" SET "RevokedAt" = now() WHERE "RevokedAt" IS NULL;` by the database administrator). Everyone
   then signs in once with their password.
8. Record the date, who approved and who did it in the go-live checklist (`docs/ops/07-go-live-checklist.md`).

**Rollback.** Restore the saved `appsettings.Production.json` and restart the service. Tokens signed with the new key then fail
validation and clients refresh again; nothing is lost.

## 3. Purge `.tokcache.json` from history (optional, owner decision)

This rewrites history and needs a force-push of every branch that contains the file, so everyone must re-clone afterwards.
Do it on a fresh mirror clone, never in a working copy:

```powershell
git clone --mirror <repository> hotelpos-purge.git
cd hotelpos-purge.git
git filter-repo --path-glob '*tokcache*' --invert-paths
git log --all -- '*tokcache*'      # must print nothing
```

Then push the rewritten refs (`git push --force --mirror`), ask collaborators to re-clone, and delete old forks/caches. A purge
does not undo the exposure of a key that was ever pushed; it only stops further copies. That is why rotation (section 2) is the
control that matters and the purge is hygiene.

## 4. Afterwards

- Keep `scripts\configure-server.ps1` the only place that generates a key.
- Rotate again when a person who knew the key leaves, or at least yearly.
- The Android release keystore password handling is a separate item (SEC-013, Phase 21).
