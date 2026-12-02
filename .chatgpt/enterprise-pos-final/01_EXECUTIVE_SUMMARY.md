# 01 Executive Summary

**Date:** 2026-12-02 · **Branch:** `feature/enterprise-restaurant-pos-final` (from `main` 6e770eb) · **Stage:** audit
and planning complete; implementation not started.

## Where the product stands
HotelPOS builds cleanly and its 1,917 automated tests pass. The core flows work on the happy path. A source audit
against the owner's restaurant scenarios found **149 issue rows**: 6 distinct P0 defects and 38 P1. Most of them
come from one design limit: **a table still behaves as if it holds one order.** Shared tables, joined tables,
additional ordering, payments and kitchen tickets all lean on that pointer.

## The six P0 defects (money, kitchen or wrong customer)
1. Opening a table with several customer groups loads the first group's order (wrong customer's bill/cancel buttons).
2. Retrying an "add more items" request after a later one can send the batch twice: a duplicate KOT, duplicate bill
   lines and stock deducted twice.
3. Opening another order screen for the same table, or for any takeaway, can delete an unconfirmed send. Re-sending
   can then duplicate the order.
4. Merging orders cancels kitchen tickets that are already cooking, while the items stay on the bill.
5. Paying a bill before the food is cooked (takeaway) removes the ticket from the kitchen screen.
6. After a full refund the shift's expected cash is short by the refund amount. In the owner's example it shows
   5,900 against 6,400 actually in the drawer.

## Plan
22 phases (30_MASTER_IMPLEMENTATION_PLAN.md). Correctness comes first: a P0 containment phase (2B), then state machines,
chairs and groups, merged tables, and ordering and drafts. After that come kitchen, cashier, payments and shifts, stock,
security, realtime, reports and printing, then the UI and design work, performance, full scenario testing, release
and UAT. Detailed executable plans exist for phases 2B–6; later phases have briefs and are planned when they start.
Where a policy is unclear, the safest default is implemented and logged in 38 for the owner to confirm (28 items).

## Verdicts (now)
- Development Ready: **No.** Six P0 defects are open.
- UAT Ready: **No.**
- Production Ready: **No.** In addition, hardware, device, printer, clean-VM and multi-terminal checks have never
  been performed (NOT VERIFIED).

## Owner input needed (does not block phases 2B–6)
- Confirm the GST policies with the restaurant's CA: when the invoice number is issued, when numbering resets, and
  packaging tax (BD-10, BD-11, BD-15).
- Should Android take payments? (BD-17; the current default is no.)
- Permission to build installers and APK in Phase 21, and to rotate the JWT signing key (SEC-010).
