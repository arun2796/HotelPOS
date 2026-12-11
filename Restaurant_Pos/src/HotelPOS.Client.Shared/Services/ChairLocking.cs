using HotelPOS.Contracts.Floor;

namespace HotelPOS.Client.Services;

// Client UAT 2026-12-11: one chair-locking workflow for every way into a dine-in order. The table screen and the order builder (Home →
// Quick Action → New order → table) both lock the party's chairs on the server first: a held order (a server draft, Submit = false)
// that owns the chairs. Only then are dishes added, served to one chair, several chairs or the whole party.
public static class ChairLocking
{
    // The request both screens send to POST api/tables/{id}/orders.
    public static CreateTableOrderRequest BuildRequest(TableDto table, string billLetter, IReadOnlyList<ChairDto> chairs) => new()
    {
        BillLetter = billLetter,
        ChairIds = chairs.Select(c => c.Id).Where(id => id > 0).ToList(),
        // Bare numbers mean this table; once a chair of a joined table is chosen the ids name every chair (numbers repeat across a group).
        ChairNumbers = SpansTables(table, chairs) ? Array.Empty<int>() : chairs.Select(c => c.Number).OrderBy(n => n).ToList(),
        GuestCount = chairs.Count,
        Submit = false,
    };

    // "Locked chairs 1, 2 - Bill A - Table T04." (or T04-C1, T12-C1 when the chairs are on joined tables).
    public static string LockedText(TableDto table, string billLetter, IReadOnlyList<ChairDto> chairs)
    {
        var spans = SpansTables(table, chairs);
        return $"Locked chairs {string.Join(", ", chairs.Select(c => spans ? c.Label : c.Number.ToString()))} - Bill {billLetter} - Table {table.Code}.";
    }

    // The same bill and the same chairs are the same lock: a retry after a lost answer keeps its idempotency key.
    public static string Signature(int tableId, CreateTableOrderRequest request) =>
        $"{tableId}|{request.BillLetter}|{string.Join(",", request.ChairIds.OrderBy(i => i))}|{string.Join(",", request.ChairNumbers)}";

    private static bool SpansTables(TableDto table, IReadOnlyList<ChairDto> chairs) => chairs.Any(c => c.TableId != table.Id);
}
