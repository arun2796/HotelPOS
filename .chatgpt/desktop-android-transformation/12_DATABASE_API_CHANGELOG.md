# 12 Database & API Changelog (transformation)

## Phase 2 — API surface
| Change | Detail |
|---|---|
| **Removed** `POST /api/auth/web/login`, `/refresh`, `/logout` | browser cookie (`hp_rt`) flow; no Desktop/Android caller (grep-verified). Android/Desktop use `/api/auth/login|refresh|logout` (token flow, unchanged). |
| **Removed** `/app/**` static hosting + SPA fallback | `UseBlazorFrameworkFiles`, default `UseStaticFiles`, `MapFallbackToFile` deleted from `Program.cs`. Retained: menu images (`/images/menu`), `/updates` (desktop installer, `latest.json`, APK), Swagger (Development), `/health`, SignalR hub. |
| Rate limiter | `/api/auth/web/login` entry removed from `LoginRateLimitingMiddleware`; `/api/auth/login` and `/api/auth/approval` still guarded. |
| Packages | `Microsoft.AspNetCore.Components.WebAssembly`, `.DevServer`, `.WebAssembly.Server` removed from `Directory.Packages.props` and `HotelPOS.Api.csproj`. |
| Database | **No schema change** in Phase 2. |

## Phase 3 — API/hub behaviour
| Change | Detail |
|---|---|
| Hub `JoinStation` / `LeaveStation` | now throw `HubException` unless the caller is Kitchen, Admin or Manager (previously any authenticated role). Kitchen pages unaffected. |
| Client behaviour | `WebRealtimeClient` pings after connect and reloads pages after a recovered hub loss. |
| Database | **No schema change** in Phase 3. |
