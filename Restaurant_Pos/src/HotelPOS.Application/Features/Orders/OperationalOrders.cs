using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Application.Features.Orders;

/// <summary>
/// Client UAT 2026-12-09 (P0): which orders the floor still has to finish. Payment alone never finishes an order: a Paid order stays
/// Active while any of its kitchen tickets is open (New, Preparing, or Ready and not yet picked up or handed over), and moves to
/// History when the last one leaves the pass (KitchenSync then closes it as Completed). The SQL form of
/// <see cref="HotelPOS.Contracts.Orders.OrderProgress.IsOperationallyActive"/>.
/// </summary>
internal static class OperationalOrders
{
    public static IQueryable<Order> Active(IQueryable<Order> orders, IQueryable<KitchenOrder> tickets) =>
        orders.Where(o => o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled
            && (o.Status != OrderStatus.Paid
                || tickets.Any(k => k.OrderId == o.Id && k.Status != KitchenOrderStatus.Completed && k.Status != KitchenOrderStatus.Cancelled)));

    public static IQueryable<Order> History(IQueryable<Order> orders, IQueryable<KitchenOrder> tickets) =>
        orders.Where(o => o.Status == OrderStatus.Completed || o.Status == OrderStatus.Cancelled
            || (o.Status == OrderStatus.Paid
                && !tickets.Any(k => k.OrderId == o.Id && k.Status != KitchenOrderStatus.Completed && k.Status != KitchenOrderStatus.Cancelled)));
}
