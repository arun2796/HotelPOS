# Order, kitchen and stock audit

Reviewed create/append/submit flows, ticket factory usage, stock reserve/restore/disposition, portions and seat selection. Exact stock decrements use a conditional update requiring sufficient remaining quantity; approximate stock floors to zero; stock movements are recorded in the surrounding transaction. Cancellation/refund paths invoke restore/disposition logic.

Seat-group conflict prevention is source-present (`SeatSelection.FindConflict`) and server-side. Required runtime checks remain: two terminals ordering last stock, kitchen ticket routing, cancelled/partially prepared stock policy, and seat-group concurrency.
