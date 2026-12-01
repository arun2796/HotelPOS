# Master issue register

Audited commit: `b2fedaf8e5ebdf490ec56a1dc1fb98cf835dc65f`.

| ID | Title | Severity | Status | Evidence | Recommended correction |
|---|---|---|---|---|---|
| HPOS-001 | Licence and signed-update cryptography cannot complete on the audited supported Windows host | P1 | CONFIRMED | `dotnet test HotelPOS.sln --no-restore` failed 18 licence/update tests with `CryptographicException: The system cannot find the file specified` from `ECDsaCng.ImportPkcs8PrivateKey`; `LicenseKeyCodec.cs:34,42,65`, `UpdateManifestSignature.cs:39,54` create provider-default ECDSA instances | Select and test a supported P-256 implementation/provider explicitly; prove keygen, issue, apply, verify, manifest signing, client verification and update download on clean supported Windows. |
| HPOS-002 | Shipped API is built with a package reported by NuGet as high severity vulnerable | P1 | CONFIRMED | Test restore/build emitted `NU1903` for `Microsoft.AspNetCore.Components.WebAssembly.Server` 10.0.13, declared in `Directory.Packages.props:46` and consumed by `HotelPOS.Api.csproj:19`; production warnings are deliberately non-fatal in `Directory.Build.props` | Identify the patched compatible version and update after review; make high/critical dependency audit a release gate. |
| HPOS-003 | Complete desktop render regression test times out | P2 | CONFIRMED | `ScreenRenderingTests.AllScreens_RenderWithoutXamlOrBindingErrors` timed out after 3 minutes at `ScreenRenderingTests.cs:84,780`; full suite therefore fails | Isolate the blocking screen/dispatcher operation, make test diagnostics identify it, and rerun at 100%, 125%, 150% DPI. |
| HPOS-004 | Android foreground-service path has unaddressed nullability and API-level warnings | P2 | SUSPECTED | Build warnings at `MainActivity.cs:94,151`, `BackgroundAlerts.cs:82,94,138,218,230`; `StartForeground(..., TypeSpecialUse)` is available only Android 34 while minimum is 26 (`HotelPOS.Android.csproj`) | Null-guard platform objects and branch foreground-service invocation by SDK/API capability; validate on Android 26-33 and 34+. |
| HPOS-005 | Bill-request retry after a committed-but-unacknowledged request is not application-level idempotent | P2 | CONFIRMED | Endpoint has `[Idempotent]` at `OrdersController.cs:89-94`, but `RequestBillCommand` has no key (`RequestBill.cs:20`); the handler returns `InvalidState` if any non-void bill already exists (`RequestBill.cs:72-80`). Unlike create/append orders, no persisted request key reconciles a lost response. | Persist/request-link the idempotency key or have same-key replay resolve the existing bill as success; add a cancellation-during-commit integration test. |

## Finding detail: HPOS-001

Affected roles/platforms: Admin and venue installer/update operators; API, desktop, licence generator. Expected: P-256 signing and PKCS#8 import succeed on supported Windows. Actual: 18 tests fail across domain, application, API and desktop tests on this Windows 10/.NET SDK 10.0.300 host. Impact: licences cannot be proven issuable/applicable and signed updates cannot be proven publishable/acceptable. Complexity: M. Regression: clean-VM test using generated keys plus the existing test suites.

## Finding detail: HPOS-002

Affected platforms: API, Web/PWA delivery. Expected: no high-severity advisory in shipped dependency graph. Actual: NuGet emits high advisory `GHSA-g27p-qf6j-c96c`; the project explicitly permits advisory warnings in production builds. Impact: known vulnerable server-side dependency can ship. Complexity: S/M pending compatibility testing.

## Finding detail: HPOS-003

Affected platforms: WPF. Expected: the declared all-screen rendering suite finishes. Actual: it did not finish within its test timeout. Root cause is not established; report does not claim a UI defect without screen-level diagnosis. Complexity: M.

## Finding detail: HPOS-004

Affected platforms: Android MAUI. Expected: foreground notification service operates safely from minimum supported Android 26. Actual: compiler/platform analyzer flags direct nullable dereferences and an Android 34 API use. Runtime reproduction is pending hardware/emulator. Complexity: S/M.

## Finding detail: HPOS-005

Affected roles/platforms: Waiter/Cashier/Manager; API, desktop/web/Android callers. Expected: retries with the same idempotency key return the original bill after an uncertain network outcome. Actual: the first committed bill makes a retry fail as already requested if the middleware record was not completed. Complexity: S.
