# Real-time and offline synchronization audit

The reviewed command pipeline queues SignalR events after transaction commit; comments and code consistently treat the database/API as authoritative. `OrderStock` uses database conditional updates and order/payment commands carry idempotency mechanisms.

HPOS-005 is a real recovery gap for bill requests. The desktop outage/reconnect end-to-end test is skipped and no LAN interruption/server restart simulation was executed, so event ordering, reconnect resync, offline drafts and duplicate-event behavior are not verified.
