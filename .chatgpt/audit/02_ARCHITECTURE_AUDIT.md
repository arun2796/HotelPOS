# Architecture audit

The dependency flow is largely clean: Domain references Contracts; Application references Domain/Contracts; Infrastructure references Application; API composes them; clients reference Contracts. MediatR pipeline order is logging, authorization, validation, transaction, business-day lock and audit. `TransactionBehavior.cs` commits with `CancellationToken.None` after a handler succeeds and invokes queued notifications after commit.

Strengths verified statically: a command is transaction-scoped, realtime work is deferred post-commit, and order stock uses conditional DB updates. Residual architectural issue is HPOS-005: middleware idempotency alone does not give bill requests the committed-response recovery implemented for order create/append and payment.
