# UAT Checklist

## Automated Pre-UAT Gates
- [x] Full solution builds cleanly in `Release` (`0` errors)
- [x] All 5 automated test suites pass (`1833` passed, `0` failed, `2` baseline live-API skips)
- [x] Zero High/Critical/Moderate NuGet vulnerabilities in `src/` and `tools/`
- [x] EF Core migrations `Phase33_BillRequestKeys` and `Phase34_ShiftReconciliationAndTableChairs` applied cleanly in PostgreSQL tests

## Manual UAT Sign-Off Items (Pending Owner / Floor Testing)
- [ ] **HPOS-F001 (Waiter My Tables):** Verify Waiter A vs Waiter B live SignalR updates across two devices and order transfer.
- [ ] **HPOS-F002 (Admin Kitchen Monitoring):** Log in as Admin on Desktop/Web and confirm live kitchen updates appear with all mutation buttons hidden and read-only banner shown.
- [ ] **HPOS-F003 (Desktop Table/Order Overview):** Open `Orders` overview on Desktop and verify merged/split/partial-payment totals match billing.
- [ ] **HPOS-F004 (Kitchen Accept & Waiter Pickup):** Test Kitchen `Accept -> Preparing -> Ready` and Waiter `Confirm pickup` -> `Picked` across Kitchen tablet and Waiter phone/Desktop.
- [ ] **HPOS-F005 (Pre-Payment Bill & Printing):** Print pre-payment bill on ESC/POS thermal printer and export PDF; confirm `"PRE-PAYMENT BILL"` header and absence of `TAX INVOICE` number prior to payment.
- [ ] **HPOS-F006 (Cash/UPI/Card Shift Reconciliation):** Run a mixed Cash + UPI + Card shift, process a UPI refund, enter UPI/Card reconciled totals at close, and verify X/Z thermal printout and Day-End summary.
- [ ] **HPOS-004 (Android Device Check):** Install Release APK on Android < API 34 and Android API 34+ devices to verify foreground alert service and WebView rendering.
- [ ] **HPOS-F007 (Table -> Chair -> Order Floor Walkthrough):** Verify visual 4/5/6/8-chair layouts on phone/tablet, concurrent two-waiter chair selection on Table `A`, KOT `"Table A - Chairs 1,3 - Order #..."` printout, table join/unjoin, order split/merge/move, and overdue reservation grace-time auto-release.
