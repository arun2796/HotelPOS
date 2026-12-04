namespace HotelPOS.Infrastructure.Persistence;

// Phase41_ShareLines: the made-up lines the old equal split of an order left behind are marked, so stock and item reports can skip them.
// Idempotent. Only the exact generated name pattern is matched ("Equal Share k/n (Order #m)"); verify on a copy of a real database in Phase 21.
public static class ShareLineBackfill
{
    public const string Sql = """
        UPDATE "OrderItems"
        SET "IsShareLine" = TRUE
        WHERE "IsShareLine" = FALSE AND "ItemName" LIKE 'Equal Share %/% (Order #%)';
        """;
}
