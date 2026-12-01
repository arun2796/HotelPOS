# 08 Role Screen Inventory (Phase 5 snapshot — Windows desktop)

Source: `ModuleRegistry` / `src/HotelPOS.Desktop/Modules/*`; role gating is by permission (API enforces it independently: `AuthorizationMatrixTests`, `authorization-matrix.txt`).

| Role | Desktop modules in the render matrix | Matrix status |
|---|---|---|
| Admin | Dashboard, Tables/My Tables/Order Overview, Orders, Kitchen Display (read-only monitor), Shifts; administration modules (Users, Devices, Sections/Floor, Menu admin, GST, Printing, Licensing, Audit…) | core screens AUTO at 11 sizes; administration forms **not** in the matrix |
| Manager | Dashboard, Day End, Shifts, Reports, Cancellation approvals | Dashboard + Shifts AUTO; Reports / Day End not in matrix |
| Cashier | Cashier workspace (queue/bill/payment), Billing queue, Shifts, cash drawer | Billing AUTO at 11 sizes (L-2 fixed) |
| Waiter | Android app primary; desktop Tables/My Tables/Order builder | Tables, My Tables AUTO; Order builder not in matrix |
| Kitchen | Android tablet primary; desktop Kitchen Display | Kitchen Display AUTO |

Gaps → remaining Phase 5/9 work: add Reports, Day End, Menu admin, Users and the Order builder to the matrix; real per-role navigation review (not done).
