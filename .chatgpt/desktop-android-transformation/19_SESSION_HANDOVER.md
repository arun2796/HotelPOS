# 19 Session Handover
**Last checkpoint:** Phase 2 (Web/PWA removal) committed; Phase 3 not started.
**Next steps:** Phase 3 — verify SEC-1..8 against source (`git ls-files` for committed auth caches; Kestrel/HSTS/cleartext Android config; hub auth+groups; idempotency races; bill ownership; reconnect catch-up; build/CI enforcement; advisories), investigate FLK-1, add `.github/workflows` CI.
**Gotchas:** stale `bin/**/*.staticwebassets*.json` after removing a project (delete ignored bin/obj); run test projects sequentially;  never run `dotnet test HotelPOS.sln` in parallel with DB suites (44 false failures); the user's own `dotnet` (PID started 19:07) must not be killed; load `HOTELPOS_TEST_POSTGRES` from the User env; tests run from `Restaurant_Pos`.
