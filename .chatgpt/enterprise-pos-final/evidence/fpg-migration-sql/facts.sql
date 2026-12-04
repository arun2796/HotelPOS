\pset format unaligned
\pset fieldsep '|'
\echo == BILLS_BY_DAY_STATUS
select date("CreatedAt") d, "Status", "PaymentStatus", count(*) n, sum("Subtotal") sub, sum("DiscountAmount") disc, sum("TaxAmount") tax, sum("RoundOff") ro, sum("GrandTotal") gt, sum("PaidAmount") paid, sum("RefundedAmount") refunded from "Bills" group by 1,2,3 order by 1,2,3;
\echo == PAYMENTS_BY_METHOD_STATUS
select date("PaidAt") d, "PaymentMethodId", "Status", count(*) n, sum("Amount") amt, sum("TenderedAmount") tend, sum("ChangeAmount") chg, count("RefundOfPaymentId") refund_rows from "Payments" group by 1,2,3 order by 1,2,3;
\echo == INVOICE_SEQ
select "Period","LastNumber" from "InvoiceCounters" order by 1;
select count(*) bills_with_invoice, count(distinct "InvoiceNumber") distinct_inv, count(*) - count(distinct "InvoiceNumber") dup_inv, count(distinct "BillNumber") distinct_billno, min("InvoiceNumber") min_inv, max("InvoiceNumber") max_inv from "Bills" where "InvoiceNumber" is not null;
\echo == INVOICE_LIST
select "Id","BillNumber","InvoiceNumber","GrandTotal","FinalizedAt" is not null fin, "SettledAt" is not null settled from "Bills" order by "Id";
\echo == STATUS_COUNTS
select 'orders', "Status", count(*) from "Orders" group by 2 union all select 'kitchen', "Status", count(*) from "KitchenOrders" group by 2 union all select 'cashshift', "Status", count(*) from "CashShifts" group by 2 union all select 'tables', "Status", count(*) from "Tables" group by 2 order by 1,2;
\echo == SHIFTS
select "Id","Status","ExpectedCash","CountedCash","Variance","FloatAmount" from "CashShifts" order by "Id";
\echo == BILLITEM_TOTALS
select count(*), sum("LineTotal") from "BillItems";
