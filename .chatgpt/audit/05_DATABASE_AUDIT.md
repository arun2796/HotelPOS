# Database audit

Reviewed EF configuration/migration inventory through Phase 32 (portions) and key application data paths. Migrations exist for tables, orders, kitchen, billing, security, cash, GST, reservations, floor layout, idempotency request keys, stock/ledger, seats/merge and portions. Conditional `ExecuteUpdateAsync` in `OrderStock` protects last-item races when invoked inside the MediatR transaction.

No migration was applied. No schema migration/rollback or backup restoration was run against a scratch PostgreSQL instance, so constraints, indexes, upgrade safety and query plans are **not runtime verified**.
