using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor;

internal sealed class ChairLifecycle
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAfterCommit _afterCommit;
    private readonly TableEvents _tableEvents;

    public ChairLifecycle(IAppDbContext db, IClock clock, IAfterCommit afterCommit, TableEvents tableEvents)
    {
        _db = db;
        _clock = clock;
        _afterCommit = afterCommit;
        _tableEvents = tableEvents;
    }

    public async Task<Result<List<Chair>>> ResolveAndOccupyAsync(
        Order order,
        Table table,
        IReadOnlyCollection<int> chairIds,
        IReadOnlyCollection<int> chairNumbers,
        string? waiterName,
        CancellationToken cancellationToken)
    {
        if (chairIds.Count == 0 && chairNumbers.Count == 0)
        {
            return new List<Chair>();
        }

        var tableChairs = await _db.Chairs
            .Where(c => c.TableId == table.Id)
            .OrderBy(c => c.Number)
            .ToListAsync(cancellationToken);

        var selected = new List<Chair>();
        foreach (var id in chairIds.Distinct())
        {
            var found = tableChairs.FirstOrDefault(c => c.Id == id);
            if (found is null)
            {
                return AppErrors.Validation("chairIds", $"Chair {id} does not belong to table {table.Code}.");
            }
            if (!selected.Contains(found))
            {
                selected.Add(found);
            }
        }

        foreach (var num in chairNumbers.Distinct().OrderBy(n => n))
        {
            var found = tableChairs.FirstOrDefault(c => c.Number == num);
            if (found is null)
            {
                return AppErrors.Validation("chairNumbers", $"Table {table.Code} does not have chair {num}.");
            }
            if (!selected.Contains(found))
            {
                selected.Add(found);
            }
        }

        var selectedIds = selected.Select(c => c.Id).ToList();
        var activeLinks = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && selectedIds.Contains(oc.ChairId) && oc.OrderId != order.Id)
            .Join(_db.Orders.AsNoTracking(), oc => oc.OrderId, o => o.Id, (oc, o) => new { oc.ChairId, o.OrderNumber, o.WaiterId })
            .ToListAsync(cancellationToken);

        if (activeLinks.Count > 0)
        {
            var blocker = activeLinks[0];
            var holderName = await _db.Users.AsNoTracking()
                .Where(u => u.Id == blocker.WaiterId)
                .Select(u => u.DisplayName)
                .FirstOrDefaultAsync(cancellationToken) ?? "another waiter";
            var chairNum = selected.First(c => c.Id == blocker.ChairId).Number;
            return new AppError(
                ErrorCodes.ConcurrencyConflict,
                $"Chair {chairNum} was just taken on table {table.Code}.");
        }

        var blockedByStatus = selected.FirstOrDefault(c => c.IsInUse && !_db.OrderChairs.Local.Any(oc => oc.ChairId == c.Id && oc.OrderId == order.Id && oc.IsActive));
        if (blockedByStatus is not null)
        {
            var alreadyOwned = await _db.OrderChairs.AsNoTracking()
                .AnyAsync(oc => oc.ChairId == blockedByStatus.Id && oc.OrderId == order.Id && oc.IsActive, cancellationToken);
            if (!alreadyOwned)
            {
                return new AppError(
                    ErrorCodes.ConcurrencyConflict,
                    $"Chair {blockedByStatus.Number} was just taken on table {table.Code} ({blockedByStatus.Status}).");
            }
        }

        var now = _clock.UtcNow;
        foreach (var chair in selected)
        {
            chair.Occupy();
            var exists = await _db.OrderChairs.AnyAsync(oc => oc.ChairId == chair.Id && oc.OrderId == order.Id && oc.IsActive, cancellationToken);
            if (!exists)
            {
                var link = new OrderChair(order, chair, now);
                order.AttachOrderChair(link);
                _db.OrderChairs.Add(link);
            }
        }

        _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(selected, table.Code, order.Id, order.OrderNumber, waiterName, billLetter: order.BillLetter));
        return selected;
    }

    public async Task MarkAwaitingBillAsync(Order order, Table? table, CancellationToken cancellationToken)
    {
        var activeLinks = await _db.OrderChairs
            .Include(oc => oc.Chair)
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .ToListAsync(cancellationToken);

        var updated = new List<Chair>();
        foreach (var link in activeLinks)
        {
            if (link.Chair is not null && (link.Chair.Status == ChairStatus.Occupied || link.Chair.Status == ChairStatus.AwaitingBill))
            {
                link.Chair.MarkAwaitingBill();
                updated.Add(link.Chair);
            }
        }

        if (updated.Count > 0 && table is not null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(updated, table.Code, order.Id, order.OrderNumber));
        }
    }

    public async Task MarkOccupiedOnReopenAsync(Order order, Table? table, CancellationToken cancellationToken)
    {
        var activeLinks = await _db.OrderChairs
            .Include(oc => oc.Chair)
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .ToListAsync(cancellationToken);

        var updated = new List<Chair>();
        foreach (var link in activeLinks)
        {
            if (link.Chair is not null && link.Chair.Status == ChairStatus.AwaitingBill)
            {
                link.Chair.Occupy();
                updated.Add(link.Chair);
            }
        }

        if (updated.Count > 0 && table is not null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(updated, table.Code, order.Id, order.OrderNumber));
        }
    }

    public async Task ReleaseOrderChairsAsync(Order order, Table? table, bool keepGuestsSeated, TableMerges merges, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var activeLinks = await _db.OrderChairs
            .Include(oc => oc.Chair)
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .ToListAsync(cancellationToken);

        var releasedChairs = new List<Chair>();
        foreach (var link in activeLinks)
        {
            link.Release(now);
            if (link.Chair is not null)
            {
                link.Chair.Release();
                releasedChairs.Add(link.Chair);
            }
        }

        if (table is not null)
        {
            var otherActiveOrder = await _db.Orders
                .Where(o => o.TableId == table.Id
                    && o.Id != order.Id
                    && o.Status != OrderStatus.Paid
                    && o.Status != OrderStatus.Completed
                    && o.Status != OrderStatus.Cancelled)
                .OrderBy(o => o.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (otherActiveOrder is not null)
            {
                if (table.CurrentOrderId == order.Id)
                {
                    table.DetachOrder(keepGuestsSeated: true);
                    // Re-point primary reference cleanly to remaining open order on this table.
                    var guestSum = await _db.Orders
                        .Where(o => o.TableId == table.Id
                            && o.Id != order.Id
                            && o.Status != OrderStatus.Paid
                            && o.Status != OrderStatus.Completed
                            && o.Status != OrderStatus.Cancelled)
                        .SumAsync(o => o.GuestCount, cancellationToken);
                    table.AttachChairOrder(otherActiveOrder, Math.Max(guestSum, 1), now);
                }
            }
            else if (table.CurrentOrderId == order.Id || table.Status != TableStatus.Available)
            {
                table.DetachOrder(keepGuestsSeated);
                var hasActiveJoin = await _db.TableJoins.AnyAsync(j => j.IsActive && j.PrimaryTableId == table.Id, cancellationToken);
                if (!hasActiveJoin)
                {
                    await merges.ReleaseCompanionsAsync(table, cancellationToken);
                }
            }
        }

        if (releasedChairs.Count > 0 && table is not null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(releasedChairs, table.Code, billLetter: order.BillLetter));
        }
    }
}
