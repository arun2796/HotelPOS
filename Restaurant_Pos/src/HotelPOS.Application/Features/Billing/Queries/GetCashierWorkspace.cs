using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Orders;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Billing.Queries;

/// <summary>
/// Phase 9 (BIL-011): the cashier workspace's extra destinations in one call: sent orders that have no bill yet, held (draft) orders, and
/// takeaway/delivery tickets that are Ready for the counter to hand over. Read-only projections; nothing here touches a bill, a payment or the kitchen.
/// The route is role-gated (Admin, Manager, Cashier); Admin sees the lists but the handover command stays behind kitchen.handover.
/// </summary>
public sealed record GetCashierWorkspaceQuery : IQuery<CashierWorkspaceDto>;

internal sealed class GetCashierWorkspaceHandler : IQueryHandler<GetCashierWorkspaceQuery, CashierWorkspaceDto>
{
    private const int MaxRows = 100;

    private static readonly OrderStatus[] ActiveStatuses =
    {
        OrderStatus.Submitted, OrderStatus.Accepted, OrderStatus.Preparing, OrderStatus.Ready, OrderStatus.Served,
    };

    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;

    public GetCashierWorkspaceHandler(IAppDbContext db, IClock clock, OrderSteps orders)
    {
        _db = db;
        _clock = clock;
        _orders = orders;
    }

    public async Task<Result<CashierWorkspaceDto>> Handle(GetCashierWorkspaceQuery request, CancellationToken cancellationToken)
    {
        var active = await _orders.SummariesAsync(
            _db.Orders.AsNoTracking()
                .Where(o => ActiveStatuses.Contains(o.Status))
                .OrderBy(o => o.SubmittedAt ?? o.CreatedAt)
                .Take(MaxRows),
            cancellationToken);

        var held = await _orders.SummariesAsync(
            _db.Orders.AsNoTracking()
                .Where(o => o.Status == OrderStatus.Draft)
                .OrderByDescending(o => o.CreatedAt)
                .Take(MaxRows),
            cancellationToken);

        var tickets = await _db.KitchenOrders.AsNoTracking()
            .Where(k => k.Status == KitchenOrderStatus.Ready && k.Order!.OrderType != OrderType.DineIn && k.Order.Status != OrderStatus.Cancelled)
            .OrderBy(k => k.ReadyAt ?? k.CreatedAt)
            .Select(k => new
            {
                k.Id,
                k.TicketNumber,
                k.OrderId,
                OrderNumber = k.Order!.OrderNumber,
                k.Order.OrderType,
                k.Order.CustomerName,
                k.Order.CustomerPhone,
                OrderStatus = k.Order.Status,
                k.ReadyAt,
                Items = k.Items.Where(i => !i.IsCancelled)
                    .Select(i => new { Name = i.OrderItem!.ItemName, i.Quantity })
                    .ToList(),
            })
            .Take(MaxRows)
            .ToListAsync(cancellationToken);

        var counter = tickets.Select(k => new CounterTicketDto
        {
            TicketId = k.Id,
            TicketNumber = k.TicketNumber,
            OrderId = k.OrderId,
            OrderNumber = k.OrderNumber,
            OrderType = k.OrderType,
            CustomerName = k.CustomerName,
            CustomerPhone = k.CustomerPhone,
            ReadyAtUtc = k.ReadyAt,
            IsPaid = k.OrderStatus is OrderStatus.Paid or OrderStatus.Completed,
            ItemCount = k.Items.Sum(i => i.Quantity),
            ItemSummary = Summarise(k.Items.Select(i => (i.Name, i.Quantity))),
        }).ToList();

        return new CashierWorkspaceDto
        {
            ServerTimeUtc = _clock.UtcNow,
            ActiveOrders = active,
            HeldOrders = held,
            CounterTickets = counter,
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
