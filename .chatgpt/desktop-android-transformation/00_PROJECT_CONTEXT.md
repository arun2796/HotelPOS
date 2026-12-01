# 00 Project Context — HotelPOS Enterprise Desktop & Android Transformation

- **Repo:** `arun2796/HotelPOS` · solution `Restaurant_Pos/HotelPOS.sln` · base branch `main` (baseline `8a758a1`)
- **Working branch:** `feature/desktop-android-transformation`
- **Started:** 2026-12-01 (Phase 1). No earlier transformation state existed; prior `.chatgpt/audit` and `.chatgpt/implementation` are *supporting evidence only*.
- **Target:** two clients only — WPF/MVVM Windows desktop (`HotelPOS.Desktop`) and .NET MAUI Blazor Hybrid Android (`HotelPOS.Android`, UI in `HotelPOS.Client.Shared`). Keep ASP.NET Core 10 API, PostgreSQL, EF Core, CQRS/MediatR, JWT, RBAC, SignalR.
- **Remove:** `HotelPOS.Web` (Blazor WASM + PWA served under `/app`).
- **Rules:** no rewrite, no new frameworks, no history rewrite, no prod deploy/credential rotation, no fabricated results. Status vocabulary per master prompt §14.4.
- **Build gotchas:** see user memory — running apps lock `bin` (use absolute `-p:OutDir`), WPF BG1002 glitch, `HOTELPOS_TEST_POSTGRES` user env var must be loaded per shell.
- **Recovery order:** 00 → 04 → 05 → 06 → 19, then `git status` / `git log`.
