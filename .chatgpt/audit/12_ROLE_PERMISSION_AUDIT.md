# Role and permission audit

Reviewed controller authorization metadata and `PermissionAuthorizationHandler`. API fallback policy requires an authenticated user; Admin bypasses individual permission claims; non-admin authorization requires matching permission claim. Billing, floor, menu, kitchen, reports, shifts, user, device and backup routes carry class/action controls.

No unauthorized-route exploit was reproduced. Authorization-matrix API tests exist and were part of the API suite, but the suite as a whole fails for licence/update cryptography. Manual role-by-role UI/API comparison is pending.
