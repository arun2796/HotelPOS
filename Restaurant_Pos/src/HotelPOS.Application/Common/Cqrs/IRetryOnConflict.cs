namespace HotelPOS.Application.Common.Cqrs;

// A command that is purely additive (appending a batch to an order) and may therefore be run again, once, in a fresh
// transaction when it lost a race with another terminal (ORD-010). After the last attempt the conflict is described for the client.
public interface IRetryOnConflict
{
    // Only requests that carry an idempotency key are re-run: the key is what makes a re-run safe to repeat for good.
    bool RetryOnConflict { get; }

    int OrderId { get; }
}
