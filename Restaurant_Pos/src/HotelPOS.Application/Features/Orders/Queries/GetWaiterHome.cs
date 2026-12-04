using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Queries;

/// <summary>
/// Phase 7 (WT2): the waiter home in one call. Ownership filter is the order's waiter (Order.WaiterId == me); the
/// handler never reads another waiter's group. Projections only, no Include chains.
/// </summary>
public sealed record GetWaiterHomeQuery : IQuery<WaiterHomeDto>;

internal sealed class GetWaiterHomeHandler : IQueryHandler<GetWaiterHomeQuery, WaiterHomeDto>
{
    private const int MaxRows = 100;

    private static readonly OrderStatus[] ClosedStatuses = { OrderStatus.Paid, OrderStatus.Completed, OrderStatus.Cancelled };

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;

    public GetWaiterHomeHandler(IAppDbContext db, ICurrentUser currentUser, IClock clock, OrderSteps orders)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _orders = orders;
    }

    public async Task<Result<WaiterHomeDto>> Handle(GetWaiterHomeQuery request, CancellationToken cancellationToken)
    {
        var me = _currentUser.UserId ?? 0;
        var now = _clock.UtcNow;

        var availableTables = await _db.Tables.AsNoTracking()
            .Where(t => t.IsActive && t.Status == TableStatus.Available && t.MergedIntoTableId == null)
            .OrderBy(t => t.Section!.SortOrder).ThenBy(t => t.SortOrder).ThenBy(t => t.Code)
            .Select(t => new WaiterAvailableTableDto
            {
                Id = t.Id,
                Code = t.Code,
                Name = t.Name,
                SectionName = t.Section != null ? t.Section.Name : string.Empty,
                Capacity = t.Capacity,
            })
            .ToListAsync(cancellationToken);

        if (me <= 0)
        {
            return new WaiterHomeDto { ServerTimeUtc = now, AvailableTables = availableTables, AvailableTableCount = availableTables.Count };
        }

        var mine = _db.Orders.AsNoTracking().Where(o => o.WaiterId == me && !ClosedStatuses.Contains(o.Status));

        var groups = await _orders.SummariesAsync(
            mine.Where(o => o.Status != OrderStatus.Draft).OrderBy(o => o.SubmittedAt ?? o.CreatedAt).Take(MaxRows), cancellationToken);

        var held = await _orders.SummariesAsync(
            mine.Where(o => o.Status == OrderStatus.Draft).OrderByDescending(o => o.CreatedAt).Take(MaxRows), cancellationToken);

        // FPG-KITCHEN (BD-04b): a PAID order's food that is still being cooked or waiting on the pass belongs on the waiter's lists until it is
        // picked up, so the tickets are read from every order of mine that is not cancelled or completed (Paid included).
        var withFood = _db.Orders.AsNoTracking().Where(o => o.WaiterId == me && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled);
        var tickets = await _db.KitchenOrders.AsNoTracking()
            .Where(k => withFood.Any(o => o.Id == k.OrderId)
                && (k.Status == KitchenOrderStatus.New || k.Status == KitchenOrderStatus.Accepted
                    || k.Status == KitchenOrderStatus.Preparing || k.Status == KitchenOrderStatus.Ready))
            .OrderBy(k => k.ReadyAt ?? k.CreatedAt)
            .Select(k => new
            {
                k.Id,
                k.TicketNumber,
                k.OrderId,
                OrderNumber = k.Order!.OrderNumber,
                k.Order.TableId,
                TableCode = k.Order.Table != null ? k.Order.Table.Code : string.Empty,
                k.Order.BillLetter,
                k.BatchNumber,
                k.SeatCode,
                k.Status,
                k.CreatedAt,
                k.ReadyAt,
                Items = k.Items.Where(i => !i.IsCancelled)
                    .Select(i => new { Name = i.OrderItem!.ItemName, i.Quantity })
                    .ToList(),
            })
            .Take(MaxRows * 2)
            .ToListAsync(cancellationToken);

        var ticketDtos = tickets.Select(k => new WaiterTicketDto
        {
            Id = k.Id,
            TicketNumber = k.TicketNumber,
            OrderId = k.OrderId,
            OrderNumber = k.OrderNumber,
            TableId = k.TableId,
            TableCode = k.TableCode,
            BillLetter = k.BillLetter,
            BatchNumber = k.BatchNumber,
            SeatCode = k.SeatCode,
            Status = k.Status,
            CreatedAtUtc = k.CreatedAt,
            ReadyAtUtc = k.ReadyAt,
            ItemCount = k.Items.Sum(i => i.Quantity),
            ItemSummary = Summarise(k.Items.Select(i => (i.Name, i.Quantity))),
        }).ToList();

        var billRequests = groups.Where(g => g.Status is OrderStatus.BillRequested or OrderStatus.Billed).ToList();

        return new WaiterHomeDto
        {
            ServerTimeUtc = now,
            Groups = groups,
            PendingTickets = ticketDtos.Where(t => t.Status != KitchenOrderStatus.Ready).ToList(),
            ReadyTickets = ticketDtos.Where(t => t.Status == KitchenOrderStatus.Ready).ToList(),
            BillRequests = billRequests,
            HeldOrders = held,
            AvailableTables = availableTables,
            AvailableTableCount = availableTables.Count,
            MyTableCount = groups.Where(g => g.TableId is not null).Select(g => g.TableId).Distinct().Count(),
        };
    }

    private static string Summarise(IEnumerable<(string Name, int Quantity)> items)
    {
        var list = items.ToList();
        var shown = list.Take(3).Select(i => i.Quantity > 1 ? $"{i.Quantity} x {i.Name}" : i.Name);
        var more = list.Count > 3 ? $" +{list.Count - 3} more" : string.Empty;
        return string.Join(", ", shown) + more;
    }
}

/// <summary>Phase 7 (WT3): the dishes ordered most in the last 7 days across the floor, top 12 (still active on the menu).</summary>
public sealed record GetFrequentItemsQuery : IQuery<IReadOnlyList<FrequentItemDto>>;

internal sealed class GetFrequentItemsHandler : IQueryHandler<GetFrequentItemsQuery, IReadOnlyList<FrequentItemDto>>
{
    private const int Days = 7;
    private const int Top = 12;

    private readonly IAppDbContext _db;
    private readonly IClock _clock;

    public GetFrequentItemsHandler(IAppDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<IReadOnlyList<FrequentItemDto>>> Handle(GetFrequentItemsQuery request, CancellationToken cancellationToken)
    {
        var since = _clock.UtcNow.AddDays(-Days);
        var rows = await _db.Orders.AsNoTracking()
            .Where(o => o.Status != OrderStatus.Cancelled && o.Status != OrderStatus.Draft && o.CreatedAt >= since)
            .SelectMany(o => o.Items.Where(i => i.Status != OrderItemStatus.Cancelled))
            .Where(i => _db.MenuItems.Any(m => m.Id == i.MenuItemId && m.IsActive && m.IsAvailable))
            .GroupBy(i => i.MenuItemId)
            .Select(g => new { MenuItemId = g.Key, Quantity = g.Sum(i => i.Quantity) })
            .OrderByDescending(f => f.Quantity)
            .Take(Top)
            .ToListAsync(cancellationToken);

        return rows.Select(r => new FrequentItemDto { MenuItemId = r.MenuItemId, Quantity = r.Quantity }).ToList();
    }
}
