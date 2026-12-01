# Business-flow audit

Static traces reviewed: order creation/append/submit, kitchen-ticket creation, bill request/split/finalize/payment/refund, table release after final settlement, and stock reserve/restore/disposition. These flows traverse client/API command boundary, authorization behavior, validation, application/domain logic, EF transaction and queued SignalR publication.

Confirmed gap: request-bill retry is ambiguous after network loss (HPOS-005). Runtime multi-terminal race scenarios were not executed because no isolated PostgreSQL/API test deployment was supplied; existing API/application tests cover many normal and concurrency cases but do not prove hardware/network recovery.
