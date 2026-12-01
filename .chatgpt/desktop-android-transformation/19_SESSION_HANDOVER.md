# 19 Session Handover
**Last checkpoint:** Phase 1 docs 00–06 written; branch created; baseline partially recorded (Domain, Client, Api done).
**Next steps:**
1. (done) Baseline recorded in 13.
2. Fix BL-1 (update stale KOT header assertion; consider unifying `KitchenTicketDto.KotHeader`), diagnose BL-2 (capture day-end 422 body).
3. Commit docs ("Phase 1: audit & baseline"), then execute Phase 2 per `02_DEPENDENCY_REMOVAL_PLAN.md`.
**Gotchas:** never run `dotnet test HotelPOS.sln` in parallel with DB suites (44 false failures); the user's own `dotnet` (PID started 19:07) must not be killed; load `HOTELPOS_TEST_POSTGRES` from the User env; tests run from `Restaurant_Pos`.
