using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Floor;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor;

// Client UAT 2026-12-10 (serving chairs): a dish may be served to one chair, several chairs, or the whole party. Every chair named must be
// one of the order's own chairs (FLR-020), on any of its joined tables; the names ("T01-C1, T02-C1") are frozen on the line when it is
// ordered, so the KOT, its reprints and the kitchen screens keep telling the kitchen the chairs it was first told.
internal static class ServingChairs
{
    public static async Task<AppError?> CheckAndLabelAsync(
        IAppDbContext db,
        IReadOnlyCollection<OrderItem> items,
        IReadOnlyCollection<int> orderChairIds,
        CancellationToken cancellationToken)
    {
        var wrong = ChairLifecycle.ItemChairError(items.SelectMany(i => i.ServingChairIds).Select(id => (int?)id), orderChairIds);
        if (wrong is not null)
        {
            return wrong;
        }

        var unlabelled = items.Where(i => i.ServingChairIds.Count > 0 && i.ServingChairsLabel is null).ToList();
        if (unlabelled.Count == 0)
        {
            return null;
        }

        var ids = unlabelled.SelectMany(i => i.ServingChairIds).Distinct().ToList();
        var chairs = await db.Chairs.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, Code = c.Table!.Code, c.Number })
            .ToDictionaryAsync(c => c.Id, c => new ChairRef(c.Code, c.Number), cancellationToken);
        foreach (var item in unlabelled)
        {
            item.SetServingChairsLabel(SeatingLabel.ServingChairsText(item.ServingChairIds.Where(chairs.ContainsKey).Select(id => chairs[id])));
        }

        return null;
    }

    // The serving label of lines written before 2026-12-10, which only had ChairId: read from the chair itself (a chair never changes table).
    public static async Task<IReadOnlyDictionary<int, string>> LegacyLabelsAsync(IAppDbContext db, IEnumerable<OrderItem?> items, CancellationToken cancellationToken)
    {
        var ids = items.Where(i => i is { ServingChairsLabel: null, ChairId: not null }).Select(i => i!.ChairId!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        return await db.Chairs.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, Code = c.Table!.Code, c.Number })
            .ToDictionaryAsync(c => c.Id, c => SeatingLabel.ChairName(c.Code, c.Number), cancellationToken);
    }

    public static string? LabelOf(OrderItem? item, IReadOnlyDictionary<int, string> legacy) =>
        item is null ? null
        : !string.IsNullOrWhiteSpace(item.ServingChairsLabel) ? item.ServingChairsLabel
        : item.ChairId is { } id && legacy.TryGetValue(id, out var name) ? name
        : null;
}
