# Billing, payment and GST audit

Reviewed request, split, finalize, add-payment and refund flows. Bills snapshot active order lines; split bills retain order/table occupancy until all parts settle; cash payment/refund integrates with the terminal shift; payment/refund have persisted idempotency keys. Request-bill is the exception described in HPOS-005.

No external GST regulation conclusion is made: exact tax compliance requires authoritative jurisdiction/date review and isolated calculation scenarios. No real payment processor, drawer, printer or day-close/refund-after-close scenario was executed.
