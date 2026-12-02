# 02 Complete Existing Project Audit — Index

The audit was split by area (2026-12-02, read-only, `main` @ 6e770eb). Each area doc has: current implementation
(file:line), requirement coverage table, issues, proposed design, existing tests and gaps.

| Area | Doc | Issues | Headline |
|---|---|---|---|
| Tables, chairs, groups, merges, reservations | 09_TABLE_CHAIR_AUDIT.md | 25 (P0 1, P1 8) | Groups are Orders with BillLetter + OrderChairs; table still driven by one `CurrentOrderId`; three conflicting merge workflows; desktop has no chair picker |
| Additional ordering, idempotency, amendments, drafts | 11_ADDITIONAL_ORDER_WORKFLOW.md (§6 = drafts, see 12) | 17 (P0 2, P1 7) | Single `LastAppendKey`; one draft slot per table + shared takeaway/delivery slots |
| Kitchen, KOT, printing | 14_KITCHEN_KOT_WORKFLOW.md | 18 (P0 1, P1 5) | Merge cancels live tickets; settle closes unprepared tickets; `/serve` bypasses pickup rules; KOT print needs live SignalR |
| Billing, GST, payments, cashier workspace | 16_BILLING_GST_PAYMENT_AUDIT.md | 17 (P0 1, P1 5) | Reopen is fine; settle-closes-tickets is the real bug; partial payments uncorrectable; no Android cashier |
| Cash shift, exceptions, reports | 17_CASH_SHIFT_RECONCILIATION.md | 18 (P0 2, P1 6) | Full refund subtracted twice (expected 5900 vs drawer 6400); attribution by device/time |
| Stock, portions, import | 18_STOCK_PORTION_AUDIT.md | 12 (P1 4) | Cancelling cooked food restocks it; blank import tax = 0 % GST |
| Desktop shell + screens | 21_DESKTOP_SHELL_NAVIGATION.md | 12 (P1 1) | Min window 1024×680 exceeds 1366×768@125 %; dead collapse code; status shown 3× |
| Android shell + pages | 22_ANDROID_RESPONSIVE_DESIGN.md | 8 | No tablet nav rail / two-pane builder; 320 px overflow |
| Roles and permissions | 05_ROLE_PERMISSION_MATRIX.md | 8 (P1 1) | Device identity client-asserted; role-name checks; no capabilities endpoint |
| Realtime, offline, security revalidation | 26_REALTIME_OFFLINE_RECOVERY.md | 14 (P1 1) | Lost-response duplicate on Android; full reloads; no gap detection; `.tokcache.json` in history |

Not yet audited in depth (scheduled): performance (Phase 16 baseline), reports PDF/Excel export fidelity (Phase 18),
installer/update/licensing (Phase 21). Prior audits in `.chatgpt/audit/` remain historical reference only.
