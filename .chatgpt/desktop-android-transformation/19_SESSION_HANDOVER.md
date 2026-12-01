# 19 Session Handover
**Last checkpoint:** Phase 3 (security/hardening) implemented + tests green; committed on `feature/desktop-android-transformation`. Phases 4–10 not started.
**Next steps:** Phase 5 — extend `ScreenRenderingTests` matrix (1024x768@100, 1280x720@100, 1366x768@125, 1920x1080@100/150, 2560x1440@150, 3840x2160@200) per role screen, inspect PNG measurements (not by eye), fix clipping. Then Phase 6.
**Open items:** GAP-1 (resync unit test), CI workflow unrun, BL-1 residual (two KOT header formats), Domain/Application full rerun, hardware verification (BLOCKED).
**Gotchas:** delete ignored `bin/obj` after removing a project (stale staticwebassets manifests); build `src/HotelPOS.Desktop` before `Desktop.Tests` (BG1002/stale-binary trap); run test projects one at a time (shared PostgreSQL); `HOTELPOS_TEST_POSTGRES` comes from the Windows User env; never kill the user's own `dotnet` processes; no `sleep` chains — use `until` loops.
