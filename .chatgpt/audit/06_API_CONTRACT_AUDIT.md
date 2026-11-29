# API contract audit

Controller inventory and authorization metadata were reviewed. API default authorization policy requires authentication; controllers apply finer permissions/roles, and critical create/append/payment/refund/print-copy routes carry the idempotency middleware marker. JWT bearer SignalR query-token handling is limited to hub paths.

Contract risk: `POST /api/orders/{id}/request-bill` is marked idempotent, but its command has no persisted request key, producing HPOS-005 rather than a successful recovery after a lost response. Full OpenAPI/client compatibility and older-client testing remain unverified.
