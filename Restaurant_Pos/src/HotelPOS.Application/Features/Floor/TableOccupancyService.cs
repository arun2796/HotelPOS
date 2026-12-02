using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using HotelPOS.Contracts.Enums;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor;

// Reads a table's active groups (its orders that are not Paid, Completed or Cancelled) the way the current unit of work
// sees them, unsaved changes included, and hands them to TableOccupancy, the only writer of the table's status, guest
// count and current-order pointer (FLR-013). Call it at the end of every command that changes a group, before saving.
public sealed class TableOccupancyService
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;

    public TableOccupancyService(IAppDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    // keepSeated: the guests were seated before the order existed, so they stay when the last group leaves.
    public async Task RecomputeAsync(Table table, CancellationToken cancellationToken, bool keepSeated = false)
    {
        var now = _clock.UtcNow;
        var tableId = table.Id;

        // Saved orders of the table, then whatever this unit of work has added or moved onto it. A query returns the tracked
        // instance, so status changes not saved yet are already in the objects; the filter below uses those values.
        var candidates = tableId == 0
            ? new List<Order>()
            : await _db.Orders.Where(o => o.TableId == tableId
                    && o.Status != OrderStatus.Paid && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled)
                .ToListAsync(cancellationToken);
        foreach (var local in _db.Orders.Local)
        {
            if (!candidates.Contains(local))
            {
                candidates.Add(local);
            }
        }

        var active = candidates
            .Where(o => (ReferenceEquals(o.Table, table) || (tableId != 0 && o.TableId == tableId)) && OrderStateMachine.IsActive(o.Status))
            .ToList();

        var readyOrderIds = new HashSet<int>();
        if (active.Count > 0)
        {
            var ids = active.Select(o => o.Id).Where(id => id != 0).ToList();
            var tickets = ids.Count == 0
                ? new List<KitchenOrder>()
                : await _db.KitchenOrders.Where(k => ids.Contains(k.OrderId)).ToListAsync(cancellationToken);
            foreach (var local in _db.KitchenOrders.Local)
            {
                if (!tickets.Contains(local))
                {
                    tickets.Add(local);
                }
            }

            foreach (var ticket in tickets.Where(t => t.Status == KitchenOrderStatus.Ready))
            {
                var owner = active.FirstOrDefault(o => ticket.OrderId != 0 ? o.Id == ticket.OrderId : ReferenceEquals(o, ticket.Order));
                if (owner is not null)
                {
                    readyOrderIds.Add(owner.Id);
                }
            }
        }

        // The chairs of a primary table count with the chairs of the tables joined to it: the party sits on all of them (MT1).
        var chairTableIds = new List<int> { tableId };
        if (tableId != 0)
        {
            chairTableIds.AddRange(await _db.Tables.Where(t => t.MergedIntoTableId == tableId).Select(t => t.Id).ToListAsync(cancellationToken));
        }

        var chairs = tableId == 0
            ? new List<Chair>()
            : await _db.Chairs.Where(c => chairTableIds.Contains(c.TableId)).ToListAsync(cancellationToken);
        var groups = active
            .Select(o => new GroupState(o.Id, o.Status, o.GuestCount, o.CreatedAt == default ? now : o.CreatedAt, readyOrderIds.Contains(o.Id) && o.Id != 0, o))
            .ToList();
        TableOccupancy.Apply(table, groups, chairs.Count(c => c.IsInUse), now, keepSeated, chairs.Count(c => c.Status == ChairStatus.Cleaning));
    }
}
