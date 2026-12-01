# 02 Web Removal — Dependency Impact & Plan

## Inventory of `HotelPOS.Web` consumers (grep over src, tests, tools, scripts, installer, docs, .github)
| Consumer | Reference | Action |
|---|---|---|
| `HotelPOS.sln` | project entry + configs | remove entry & nested-project mapping |
| `HotelPOS.Api.csproj:14,19` | ProjectReference; `Components.WebAssembly.Server` | remove both |
| `HotelPOS.Api/Program.cs:134-137,150-151` | `UseBlazorFrameworkFiles`, default `UseStaticFiles`, `/app` fallback | remove; keep menu-image + `/updates` static files, Swagger, SignalR, `/health` |
| `Controllers/WebAuthController.cs` | cookie login/refresh/logout for browser | remove (browser-only; shrinks CSRF/cookie surface). Android/Desktop use `/api/auth/*` |
| `Client.Shared/Services/SessionTransports.cs` `CookieSessionTransport` | browser transport | remove class; keep `TokenSessionTransport`, `SessionHttp` |
| `Client.Shared.csproj` `<SupportedPlatform Include="browser"/>` | WASM target | remove; update comment |
| `Api.Tests/WebAuthTests.cs`, `Api.Tests/WebFlowTests.cs` | test the removed endpoints / /app hosting | remove (feature deleted; neither validates shared Android functionality — re-check WebFlowTests body first) |
| `Api/Common/LoginRateLimitingMiddleware.cs:126` | throttles `/api/auth/web/login` | drop that path entry (keep `/api/auth/login`) |
| `Client.Shared/Services/ClientHost.cs:42` | doc comment mentions cookie flow | update comment |
| `Api.Tests/Support/TestWebRoot.cs` + `ApiFactory` | copies Web index.html | remove usage |
| `Directory.Packages.props` | 3 WASM PackageVersions | remove |
| `tests/HotelPOS.Web.Tests/` | empty bin/obj only | untracked residue, ignore |
| docs `ops/01,02,07,09`, `phases/*`, `01-architecture`, `03-api-reference`, `05-desktop` | `/app` browser instructions | rewrite/annotate |

## Must be retained (verified independent of Web)
Client.Shared pages/components/css/js/fonts; all `Client.Tests` (bUnit, reference Shared only); Android host; `/updates` APK + desktop update delivery; menu images; SignalR hub; Swagger (Development); `/health`.

## Not found (nothing to remove)
No deployment scripts/installer/workflow references Web (`build/*.ps1`, `installer/*.iss` clean). `Client.Shared` has no browser-only JS dependency (`notify.js`/`storage.js` live only in Web; Android has `MauiAlertSignal`/`MauiStorage`).

## Risks
- `IBrowserStorage`/`WebAuthState`/`WebApiClient` names are historical, not browser-bound — **do not delete**.
- Removing `WebAuthController` removes `/api/auth/web/*` (public contract). Mitigation: documented in `12_DATABASE_API_CHANGELOG.md`; no desktop/Android caller (grep-verified before delete).

## Gate
Solution builds (Api, Desktop, Client.Shared, Android), Api.Tests + Client.Tests green, grep for `HotelPOS.Web|WebAssembly|service-worker` in src/tests = 0.
