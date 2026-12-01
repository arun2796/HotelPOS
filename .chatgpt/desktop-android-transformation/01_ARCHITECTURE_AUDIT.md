# 01 Architecture Audit (Phase 1) — verified against commit `8a758a1`

| Project | Role | Files (cs/razor/xaml) |
|---|---|---|
| HotelPOS.Contracts | DTOs, routes, error codes, signing helpers | 77 |
| HotelPOS.Domain | Entities/rules: Orders, Billing, Cash, Floor, Kitchen, Menu, Gst, Identity, Licensing | 59 |
| HotelPOS.Application | CQRS handlers (MediatR) under `Features/*`, Security | 344 |
| HotelPOS.Infrastructure | EF Core/PostgreSQL, 28 migrations, media, printing | 102 |
| HotelPOS.Api | ASP.NET Core 10: 27 controllers, SignalR `RestaurantHub`, middleware (rate-limit, access, licence, idempotency) | 50 |
| HotelPOS.Desktop | WPF MVVM; Modules: Admin Auth Billing Cash Common Config Customers Dashboard Expenses Gst Kitchen Licensing MenuAdmin Orders Printing Reports Reservations Tables | 307 |
| HotelPOS.Client.Shared | Razor class lib: Pages (Waiter x5, Kitchen x6, SignIn, Settings, ChangePassword), Shared components, Layout, Services, wwwroot css/js/fonts | 83 |
| HotelPOS.Android | MAUI Blazor Hybrid host: own `index.html`, `theme.js`, `viewport.js`, `MauiProgram`, `MauiHostServices` (storage, alert, token store) | 14 |
| **HotelPOS.Web** | Blazor WASM + PWA host (`/app`), 5 source files + `service-worker*.js`, `manifest.webmanifest`, 4 JS bridges | 5 |
| tools | LoadTest, LicenseGenerator | — |
| tests | Domain, Application, Api, Desktop, Client (bUnit); `Web.Tests` = empty bin/obj residue | — |

## Key findings (Phase 1)
1. **Android does not reference `HotelPOS.Web`.** It consumes `Client.Shared` only (verified: `HotelPOS.Android.csproj` has no Web reference; own `wwwroot/index.html`).
2. **Only the API references Web** (`HotelPOS.Api.csproj:14` ProjectReference, `:19` `Components.WebAssembly.Server`; `Program.cs:136-137,150-151` `UseBlazorFrameworkFiles`, default `UseStaticFiles`, `MapFallbackToFile("/app/...")`).
3. **Browser-only auth surface:** `WebAuthController` (`/api/auth/web/{login,refresh,logout}`, HttpOnly cookie), `CookieSessionTransport` in `Client.Shared/Services/SessionTransports.cs`, 6 tests in `Api.Tests/WebAuthTests.cs`.
4. Android uses `TokenSessionTransport` against `/api/auth/login` with a secure token store — independent of the cookie path.
5. `tests/HotelPOS.Api.Tests/Support/TestWebRoot.cs` copies `src/HotelPOS.Web/wwwroot/index.html` — hard test dependency on Web.
6. `.github/workflows/` is **empty** (only `actions/build-android`) → no CI/regression gate exists (Phase 3 item).
7. Docs (`docs/ops/01,02,07,09`, `docs/phases/*`) tell operators to use `https://<server>:5001/app` in a phone browser — must be rewritten for the Android app only.
8. `Directory.Packages.props:43-46` pins WebAssembly/DevServer 10.0.8 and WebAssembly.Server 10.0.15 — removable.
9. Previous remediation (HPOS-001..005) is claimed fixed in `.chatgpt/implementation`; to be re-verified by the baseline test run, not trusted.

Status: Phase 1 architecture audit — **ANALYZED**. Baseline build/test result: see `13_REGRESSION_TEST_REPORT.md`.
