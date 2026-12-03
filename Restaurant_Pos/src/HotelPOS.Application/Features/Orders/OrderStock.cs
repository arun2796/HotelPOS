using HotelPOS.Application.Features.Menu;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Domain.Menu;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders;

// The kitchen's stock count (idlis per steaming vessel, portions of biryani). "Process" commits the order, so that is
// when the count goes down; cancelling a sent dish puts the portions back. An item that reaches zero is switched off
// on every captain's menu through the usual MenuChanged event.
//
// The count changes with one conditional UPDATE per item, not through the tracked entity: two captains sending the
// last portions at the same moment queue on the row lock and the second one is told what is left, instead of one of
// them failing with a "changed by another user" error. A refused order rolls the whole command back.
internal sealed class OrderStock
{
    private readonly IAppDbContext _db;
    private readonly IMenuVersionStore _versions;
    private readonly IRealtimeNotifier _realtime;
    private readonly IClock _clock;
    private readonly IAfterCommit _afterCommit;

    // Ledger rows written before their order exists (a new order has no id yet): LinkPending ties them to it.
    private readonly List<StockMovement> _unlinked = new();

    // Dishes whose count changed in this command: their new state is sent as the live StockChanged event.
    private readonly HashSet<int> _touched = new();

    public OrderStock(IAppDbContext db, IMenuVersionStore versions, IRealtimeNotifier realtime, IClock clock, IAfterCommit afterCommit)
    {
        _db = db;
        _versions = versions;
        _realtime = realtime;
        _clock = clock;
        _afterCommit = afterCommit;
    }

    // Returns the error to show the captain, or null when the order may go to the kitchen.
    //
    // STK-009: dishes are reserved in id order (two carts {X,Y} and {Y,X} cannot deadlock), each with ONE statement that
    // locks the row, checks and updates it and returns the count before and after, so the ledger is exact even under
    // load. Every short dish is collected, then one refusal lists them all ("Only 2 portions of Idli available");
    // the command's transaction rolls back the dishes that did go through.
    public async Task<AppError?> ReserveAsync(IEnumerable<OrderItem> items, CancellationToken cancellationToken, int? orderId = null)
    {
        var wanted = await QuantitiesAsync(items, cancellationToken);
        if (wanted.Count == 0)
        {
            return null;
        }

        var ids = wanted.Keys.OrderBy(k => k).ToList();
        var current = await _db.MenuItems.AsNoTracking().Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, cancellationToken);
        var shortages = new List<StockShortageDto>();
        var changed = false;
        foreach (var id in ids)
        {
            var quantity = wanted[id];
            if (!current.TryGetValue(id, out var item))
            {
                continue;
            }

            if (!item.IsAvailable)
            {
                shortages.Add(Shortage(item, quantity));
                continue;
            }

            if (item.StockMode == StockTrackingMode.None)
            {
                continue;
            }

            // Exact: only while enough is left. Approximate: always, the count just stops at zero.
            var taken = await _db.TakeStockAsync(id, quantity, cancellationToken);
            if (taken is not null)
            {
                changed = true;
                _touched.Add(id);
                Record(id, StockMovementType.OrderReservation, taken.Previous, taken.Remaining - taken.Previous, taken.Remaining, orderId, null);
                continue;
            }

            // Somebody else took the last portions between the check and the update: say what is left now.
            var now = await _db.MenuItems.AsNoTracking().FirstAsync(m => m.Id == id, cancellationToken);
            shortages.Add(Shortage(now, quantity));
        }

        if (shortages.Count > 0)
        {
            return new AppError(ErrorCodes.BusinessRule, ShortageMessage(shortages)) { Data = shortages };
        }

        if (changed)
        {
            await PublishMenuChangeAsync(cancellationToken);
        }

        return null;
    }

    private static StockShortageDto Shortage(MenuItem item, int requested) => new()
    {
        MenuItemId = item.Id,
        Name = item.Name,
        Requested = requested,
        Available = item.IsAvailable && item.IsStockTracked ? Math.Max(0, item.StockRemaining ?? 0) : 0,
        ManuallyUnavailable = item.ManuallyUnavailable,
    };

    private static string ShortageMessage(IReadOnlyList<StockShortageDto> shortages)
    {
        var lines = shortages.Select(s => s.Available > 0
            ? $"Only {s.Available} portion{(s.Available == 1 ? "" : "s")} of {s.Name} available ({s.Requested} ordered)"
            : $"{s.Name} has just run out");
        return $"{string.Join("; ", lines)}. Reduce the quantity or pick another dish.";
    }


    // Dishes that were with the kitchen and were cancelled: the portions go back.
    public async Task RestoreAsync(IEnumerable<OrderItem> items, CancellationToken cancellationToken, int? orderId = null, string? remarks = null)
    {
        await RestoreQuantitiesAsync(await QuantitiesAsync(items, cancellationToken), cancellationToken, orderId, remarks);
    }

    // ORD-007: part of a line goes back (Idli x4 reduced to x3 before the kitchen started: one portion returns).
    public async Task RestorePartAsync(OrderItem item, int quantity, CancellationToken cancellationToken, int? orderId = null, string? remarks = null)
    {
        if (item.IsShareLine || quantity <= 0)
        {
            return;
        }

        var units = await QuantitiesAsync(new[] { item }, cancellationToken, quantity);
        await RestoreQuantitiesAsync(units, cancellationToken, orderId, remarks);
    }

    private async Task RestoreQuantitiesAsync(Dictionary<int, int> wanted, CancellationToken cancellationToken, int? orderId, string? remarks)
    {
        var changed = false;
        foreach (var (id, quantity) in wanted)
        {
            var rows = await _db.MenuItems
                .Where(m => m.Id == id && m.StockMode != StockTrackingMode.None && m.StockRemaining != null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.IsAvailable, m => !m.ManuallyUnavailable)
                    .SetProperty(m => m.StockRemaining, m => m.StockRemaining + quantity), cancellationToken);
            changed |= rows > 0;
            if (rows > 0) { _touched.Add(id); }
            if (rows > 0)
            {
                var after = await _db.MenuItems.AsNoTracking().Where(m => m.Id == id).Select(m => m.StockRemaining ?? 0).FirstAsync(cancellationToken);
                Record(id, StockMovementType.OrderRelease, after - quantity, quantity, after, orderId, remarks);
            }
        }

        if (changed)
        {
            await PublishMenuChangeAsync(cancellationToken);
        }
    }

    // A bill was voided or refunded: the food that was with the kitchen goes back on the count (Restock) or is written off
    // (Waste: put back and taken off again, so the ledger shows both and the count stays as it is). With no choice, a dish
    // the kitchen had not started goes back and one it had started is written off.
    public async Task DisposeAsync(
        IEnumerable<(OrderItem Item, bool Started)> lines,
        StockDisposition? choice,
        string reason,
        int orderId,
        CancellationToken cancellationToken,
        StockMovementType wasteType = StockMovementType.Waste,
        string releaseRemark = "Order voided or refunded")
    {
        var restock = new Dictionary<int, int>();
        var waste = new Dictionary<int, int>();
        foreach (var (item, started) in lines)
        {
            if (item.Status == OrderItemStatus.Cancelled || item.IsShareLine)
            {
                continue;
            }

            var toWaste = choice is { } c ? c == StockDisposition.Waste : started;
            var target = toWaste ? waste : restock;
            target[item.MenuItemId] = target.GetValueOrDefault(item.MenuItemId) + item.Quantity;
        }

        var changed = false;
        foreach (var (id, quantity) in restock)
        {
            var rows = await _db.MenuItems
                .Where(m => m.Id == id && m.StockMode != StockTrackingMode.None && m.StockRemaining != null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.IsAvailable, m => !m.ManuallyUnavailable)
                    .SetProperty(m => m.StockRemaining, m => m.StockRemaining + quantity), cancellationToken);
            if (rows > 0)
            {
                changed = true;
                _touched.Add(id);
                var after = await _db.MenuItems.AsNoTracking().Where(m => m.Id == id).Select(m => m.StockRemaining ?? 0).FirstAsync(cancellationToken);
                Record(id, StockMovementType.OrderRelease, after - quantity, quantity, after, orderId, $"Returned to stock: {reason}");
            }
        }

        foreach (var (id, quantity) in waste)
        {
            var item = await _db.MenuItems.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
            if (item is null || item.StockMode == StockTrackingMode.None || item.StockRemaining is null)
            {
                continue;
            }

            var now = item.StockRemaining.Value;
            Record(id, StockMovementType.OrderRelease, now, quantity, now + quantity, orderId, releaseRemark);
            Record(id, wasteType, now + quantity, -quantity, now, orderId, wasteType == StockMovementType.PreparedCancelled ? $"Cancelled after the kitchen started: {reason}" : $"Written off: {reason}");
        }

        if (changed)
        {
            await PublishMenuChangeAsync(cancellationToken);
        }
    }

    // ORD-007 / STK-001: part (or all) of a line is written off instead of going back on the count: the ledger shows the release and
    // a Waste row (PreparedCancelled when the kitchen had started the dish), so the count stays as it is. Used by an amend that removes food that is written off.
    public async Task WritePartOffAsync(OrderItem item, int quantity, string? reason, int orderId, CancellationToken cancellationToken, StockMovementType wasteType = StockMovementType.Waste)
    {
        if (item.IsShareLine || quantity <= 0)
        {
            return;
        }

        var why = string.IsNullOrWhiteSpace(reason) ? "amended" : reason.Trim();
        foreach (var (id, units) in await QuantitiesAsync(new[] { item }, cancellationToken, quantity))
        {
            var menuItem = await _db.MenuItems.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
            if (menuItem is null || menuItem.StockMode == StockTrackingMode.None || menuItem.StockRemaining is null)
            {
                continue;
            }

            var now = menuItem.StockRemaining.Value;
            Record(id, StockMovementType.OrderRelease, now, units, now + units, orderId, "Dish amended");
            Record(id, wasteType, now + units, -units, now, orderId, wasteType == StockMovementType.PreparedCancelled ? $"Cancelled after the kitchen started: {why}" : $"Written off: {why}");
        }
    }

    // An order or a dish was cancelled (STK-001/002, BD-21). Food the kitchen had NOT started goes back on the count;
    // food it had started (ticket Preparing, Ready or Completed) is never put back: the ledger shows the release and a
    // PreparedCancelled row (or Waste when the supervisor chose "Write off"), so the count stays as it is.
    // A "Restock" choice only applies to unstarted lines; it cannot put cooked food back.
    public Task DisposeCancelledAsync(
        IEnumerable<(OrderItem Item, bool Started)> lines,
        StockDisposition? choice,
        string? reason,
        int orderId,
        CancellationToken cancellationToken)
    {
        var all = lines.Where(l => l.Item.Status == OrderItemStatus.Sent).ToList();
        var why = string.IsNullOrWhiteSpace(reason) ? "cancelled" : reason.Trim();
        return DisposeCancelledCoreAsync(all, choice, why, orderId, cancellationToken);
    }

    private async Task DisposeCancelledCoreAsync(
        List<(OrderItem Item, bool Started)> lines,
        StockDisposition? choice,
        string reason,
        int orderId,
        CancellationToken cancellationToken)
    {
        var unstarted = lines.Where(l => !l.Started).ToList();
        var started = lines.Where(l => l.Started).Select(l => (l.Item, true)).ToList();
        if (unstarted.Count > 0)
        {
            await DisposeAsync(unstarted, choice ?? StockDisposition.Restock, reason, orderId, cancellationToken);
        }

        if (started.Count > 0)
        {
            await DisposeAsync(started, StockDisposition.Waste, reason, orderId, cancellationToken,
                choice == StockDisposition.Waste ? StockMovementType.Waste : StockMovementType.PreparedCancelled,
                "Cancelled order or dish");
        }
    }

    // One ledger row, saved with the order's own transaction.
    private void Record(int menuItemId, StockMovementType type, int previous, int changed, int now, int? orderId, string? remarks)
    {
        var movement = new StockMovement(menuItemId, type, previous, changed, now, orderId, remarks);
        _db.StockMovements.Add(movement);
        if (orderId is null)
        {
            _unlinked.Add(movement);
        }
    }

    public void LinkPending(Order order)
    {
        foreach (var movement in _unlinked)
        {
            movement.LinkOrder(order);
        }

        _unlinked.Clear();
    }

    // The supervisor changed a count or a switch: every client reloads the menu.
    public async Task PublishMenuChangeAsync(CancellationToken cancellationToken)
    {
        var version = await _versions.BumpAsync(cancellationToken);
        if (_touched.Count > 0)
        {
            StockEvents.Enqueue(_afterCommit, _realtime, _clock, version, await StockEvents.ReadAsync(_db, _touched.ToList(), cancellationToken));
            _touched.Clear();
        }

        _afterCommit.Enqueue(() => _realtime.PublishAsync(HubEvents.MenuChanged, new MenuChangedEvent
        {
            OccurredAtUtc = _clock.UtcNow,
            MenuVersion = version,
            EntityVersion = version.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, RealtimeAudience.All, CancellationToken.None));
    }

    // Stock counts a set of lines takes (BD-19): quantity x StockUnitsPerPortion of the line's portion (1 when it has none), summed per
    // dish and rounded UP to a whole count, so a half-portion never oversells. `overrideQuantity` replaces the single line's quantity
    // (a partial cancel). Counts are whole numbers, so many halves are exact only per request (ruling: ceil per dish per request).
    private async Task<Dictionary<int, int>> QuantitiesAsync(IEnumerable<OrderItem> items, CancellationToken cancellationToken, int? overrideQuantity = null)
    {
        var lines = items.Where(i => i.Status != OrderItemStatus.Cancelled && !i.IsShareLine || overrideQuantity is not null).ToList();
        var portionIds = lines.Where(l => l.PortionId is not null).Select(l => l.PortionId!.Value).Distinct().ToList();
        var units = portionIds.Count == 0
            ? new Dictionary<int, decimal>()
            : await _db.MenuItemPortions.AsNoTracking().Where(p => portionIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.StockUnitsPerPortion, cancellationToken);
        return lines.GroupBy(l => l.MenuItemId).ToDictionary(
            g => g.Key,
            g => (int)Math.Ceiling(g.Sum(l => (overrideQuantity ?? l.Quantity) * (l.PortionId is { } pid && units.TryGetValue(pid, out var u) ? u : 1m))));
    }
}
