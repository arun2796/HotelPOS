# 15 Windows Installer Report

**Status: NOT BUILT, NOT VERIFIED — skipped on the owner's instruction (2026-12-02: "no need to build the app and desktop installer").**

- Installer sources (`Restaurant_Pos/installer/server.iss`, `client.iss`, `build/publish.ps1`) were **not** executed and **not** reviewed for this release. Since the baseline they changed only indirectly: the `HotelPOS.Web` project and its publish step no longer exist (no installer or script referenced it — grep of `build/` and `installer/` was clean in Phase 2).
- No installer artefact exists for this branch. Earlier artefacts (0.1.1 / 0.1.2 builds recorded in the project memory) predate Phases 2–8 and must not be treated as this release.
- Not tested: clean-VM install, upgrade over an existing install, uninstall, service registration, firewall rule, certificate creation, auto-update delivery from `/updates`, database creation on a machine without PostgreSQL.

**Before any production use:** rebuild with `build/publish.ps1`, install on a clean Windows VM, run the go-live checklist `Restaurant_Pos/docs/ops/07-go-live-checklist.md`, then fill `17_UAT_CHECKLIST.md`.
