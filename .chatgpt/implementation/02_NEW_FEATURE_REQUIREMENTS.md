# New Feature Requirements Traceability Matrix

| ID | Feature | Target Platforms | Phase | Status |
|---|---|---|---|---|
| HPOS-F001 | Waiter dashboard: My Tables (filtered by authenticated waiter identity, live status/reassignment/totals) | API, Application, Desktop, Web, Android (`Client.Shared`) | C | AUTOMATED TEST VERIFIED |
| HPOS-F002 | Desktop Admin kitchen monitoring mode (read-only UI + server-side mutation enforcement) | API, Application, Desktop | D | AUTOMATED TEST VERIFIED |
| HPOS-F003 | Desktop live table order overview (multi-select, filters, server summary cards, expandable details) | API, Application, Desktop | C | AUTOMATED TEST VERIFIED |
| HPOS-F004 | Mobile kitchen simplified workflow (`New -> Accept -> Preparing -> Ready -> Waiter confirms pickup -> Picked`) | Domain, Application, API, Web, Android (`Client.Shared`) | D | AUTOMATED TEST VERIFIED |
| HPOS-F005 | Pre-payment persistent unpaid bill with GST (CGST/SGST) and parcel charges + `HPOS-005` idempotency | Domain, Application, Infrastructure, API, Desktop, Web, Android | E | AUTOMATED TEST VERIFIED |
| HPOS-F006 | Cash shift UPI and Card reconciliation, mixed payment allocation, refunds, and exports/reports | Domain, Application, Infrastructure, API, Desktop | F | AUTOMATED TEST VERIFIED |
| HPOS-F007 | Table -> Chair -> Order System (replacing legacy seat chips on Add Items, chair layout & concurrency, join/split/merge/move, KOT, reservations & waiting list, FloorMap & reports) | Domain, Application, Infrastructure, Contracts, API, Desktop, Web, Android (`Client.Shared`) | H | AUTOMATED TEST VERIFIED |
