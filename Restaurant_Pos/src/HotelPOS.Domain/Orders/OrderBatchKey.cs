namespace HotelPOS.Domain.Orders;

// One row per Idempotency-Key that appended a batch to an order. Unlike Order.LastAppendKey (only the latest key) it
// remembers every append for ever, so an append retried after a later one, a server restart or the expiry of the API's
// key store can never send the kitchen the same batch twice (ORD-001). Rows are never deleted.
public sealed class OrderBatchKey
{
    private OrderBatchKey()
    {
    }

    public OrderBatchKey(Guid idempotencyKey, int orderId, int batchNumber, DateTime nowUtc)
    {
        IdempotencyKey = idempotencyKey;
        OrderId = orderId;
        BatchNumber = batchNumber;
        CreatedAtUtc = nowUtc;
    }

    public Guid IdempotencyKey { get; private set; }
    public int OrderId { get; private set; }
    public int BatchNumber { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
}
