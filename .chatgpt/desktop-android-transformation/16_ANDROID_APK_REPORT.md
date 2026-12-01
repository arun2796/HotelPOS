# 16 Android APK Report

**Status: APK NOT BUILT, NOT VERIFIED — skipped on the owner's instruction (2026-12-02).**

What *was* done (compile level only):
- `dotnet build src/HotelPOS.Android -c Debug` succeeded with 0 warnings / 0 errors after Phase 2 (Web removal), after the Phase 3 `ServerAddress` move and after the Phase 6 CSS/markup changes (see `13_REGRESSION_TEST_REPORT.md`; the final run is in `evidence/p9-build-android-debug.log`).
- The shared UI that the APK hosts (`HotelPOS.Client.Shared`) passes 297 bUnit tests and a headless-browser layout audit at 11 viewports in light and dark (`09_DEVICE_COMPATIBILITY_MATRIX.md`).

What was **not** done:
- No Release build, no signing with the release keystore, no APK artefact, no install on any phone or tablet, no emulator run, no test on Android 26–33 vs 34+ (HPOS-004 foreground-service path is build-verified only), no on-screen-keyboard, rotation, safe-area, background-alert or battery behaviour check, no cleartext-LAN vs HTTPS-with-user-CA check on a device.

**Before any production use:** build a signed Release APK, install on at least one phone and one tablet, and run sections B, C, F and G of `17_UAT_CHECKLIST.md`.
