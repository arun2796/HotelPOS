# Sprint state — final enterprise product polish (2026-12-05)

- Branch: `feature/final-enterprise-product-polish` (from main ffe3a7b; origin/main unchanged at start)
- Version: 0.3.2 (a899cee) — demo candidate
- Deadline: client demo 17:30 IST (grace 18:00)
- Milestone: 4 — demo candidate built: C:/a-personal/release-0.3.2 (server/client installers, debug-signed APK)

## Integrated work
| Commit | Stream | What |
|---|---|---|
| aeef43d, eb2f697 | shell / android css | sidebar alignment, one icon size, accent bar, title trimming; phone/tablet/kitchen-tablet CSS |
| a873287, d01e66d, de43eed | design system | owner palette light/dark (WPF + web tokens, contract tests), light sidebar, `OnAccent` token, cashier pay row at 1024x768, dark bill-amount fix |
| 0fd81cc, 8096a8b, 50afa97 | workflow | kitchen Ready wording, one primary action on takeaway (Hand over), no double completion test, Combine tick follows server rules |
| b457457, c201e67, 36eca45 | performance | desktop refresh coalescing, DPAPI secret cache, parallel loads on table details/order builder, Android credential cache, closed-page subscription leak |
| df7f614 | lead | kitchen primary buttons readable in dark mode |

## Confirmed defects fixed
- Kitchen "Waiting for waiter pickup" contradicted the Served action (Android + WPF).
- Takeaway Ready ticket showed both Served and Hand over.
- Combine tick counted bills, not orders (split-order / part-paid sibling offered a combine the API rejects).
- Cashier Change due scrolled out of view at 1024x768.
- Bill-queue amount black on dark card.
- Desktop billing/cashier/active-orders reloaded once per hub event (bill request = 2 overlapping full reloads).
- Waiter pages could keep live handlers after leaving during connection start.

## Verified (no change needed)
- Parcel 4 x 40 + 5 = 165 (ParcelChargePerLineTests); repeat KOT batches add only new lines, stock taken once.
- Completed ticket cannot be completed again by another pickup path; payment never completes a ticket.
- Phase 31 -> 50 upgrade on a scratch copy of hotelpos_dev (hotelpos_demo_1205): 20 migrations applied, PackagingPerLine present, /health Healthy.

## Test evidence
- Agents' filtered runs: Domain 377, Application(PG) 158, Client 197+59+53, Desktop 188+220+106 — all pass.
- Full regression on df7f614 (code = 0.3.2): Domain 821/821, Application 641/642 (BillingTests.TwoPaymentsAtOnce flaked under build load; 30/30 billing x3 re-runs pass), Api 341/341, Client 501/501, Desktop 761/763 (2 skipped).
- Android compiles (Release, SDK 10.0.300) — 0 errors.

## Performance evidence
- evidence/perf.md: table details with bill (bUnit, 80 ms/call) 549 -> 264 ms; desktop secret read 0.996 -> 0.362 ms/call. Real devices not measured.

## Screenshots (evidence/screens)
- palette-shell-dashboard-{light,dark}, palette-cashier-bill-1366-light, palette-cashier-overtender-1024-light, palette-cashier-rail-collapsed-dark (WPF rendering harness, real XAML, fixture data)
- android-* (bUnit markup + real CSS in headless Chromium; no MainLayout chrome; menu columns pinned to 1 by the test)

## Environment limits
- Owner's 4-panel reference image not available here; design follows the written spec.
- No physical printer, phone, LAN or emulator run in this sprint. Android workload only on SDK 10.0.300.

## Next action
Owner: run the demo on 0.3.2; push branch + PR for CI when approved; release-signed APK needs keystore password.
