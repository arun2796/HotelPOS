# 08 Restaurant Scenario Matrix

Columns per spec §29 (SC2). Rows are added by each phase gate with the test that proves them; Phase 19 completes the
matrix and the 22-step full-day simulation. Status: Planned / Automated (test name) / Manual / Blocked.

| ID | Family | Scenario (04 ref) | Role · Device | Proof | Status |
|---|---|---|---|---|---|
| S-SEAT-01..14 | Seating | §28 seating list (TC1–TC8) | Waiter · Android/Desktop | Phase 4 tests | Planned |
| S-MERGE-01..13 | Merged tables | §28 merged list (MT1–MT9) | Waiter/Manager | Phase 5 tests | Planned |
| S-ORD-01..17 | Orders | §28 order list (AO1–AO5, DR1–DR3) | Waiter/Cashier | Phase 6 tests | Planned |
| S-KIT-01..14 | Kitchen | §28 kitchen list (KT1–KT5) | Kitchen/Waiter | Phase 8 tests | Planned |
| S-CASH-01..20 | Cashier | §28 cashier list (CA, BL, PS) | Cashier/Manager | Phases 9–10 tests | Planned |
| S-REC-01..13 | Recovery | §28 recovery list (RC1–RC3) | All | Phase 17 tests | Planned |
| S-DAY-01 | Full day | 22-step simulation (SC1) | All | Phase 19 | Planned |

Detailed per-scenario columns (preconditions, start state, actions, expected UI/API/DB/kitchen/stock/chairs/money/
events, actual, evidence) are filled in the per-family tables below as each phase lands.
