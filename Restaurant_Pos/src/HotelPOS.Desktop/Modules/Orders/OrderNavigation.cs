using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;

namespace HotelPOS.Desktop.Modules.Orders;

/// <summary>Opens the Orders screen on one order (its detail pane), by order id; used for orders that have no table to open.</summary>
public sealed record OrderFocus(int OrderId);

/// <summary>
/// UAT-05 (owner trial 2026-12-08): one channel-aware way to reach an order from the Dashboard, Orders, My Orders and the table screen.
/// Every active order is reached by its OrderId, whatever the channel. A dine-in order lives on its table; a takeaway or delivery has none,
/// so "View" opens the order itself and "Continue order" opens the builder on that same order, keeping its channel. Nothing is billed or
/// changed just by looking at an order: Bill is its own action.
/// </summary>
public static class OrderNavigation
{
    /// <summary>Takeaway or delivery: no table. An order from an older server carries no channel (0) and is judged by its table.</summary>
    public static bool IsPacked(OrderType type) => type is OrderType.Takeaway or OrderType.Delivery;

    /// <summary>An order whose items may still be added to (or, once paid, followed by a supplemental order; the builder sends it that way).</summary>
    public static bool CanContinue(OrderStatus status) =>
        status is OrderStatus.Draft or OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.Preparing or OrderStatus.Ready or OrderStatus.Served
            or OrderStatus.BillRequested or OrderStatus.Paid or OrderStatus.Completed;

    /// <summary>"T05", or "Takeaway" / "Delivery" for an order without a table: the builder's title reads "Delivery · Adding to order #1024".</summary>
    public static string Label(OrderType type, string? tableCode) => type switch
    {
        OrderType.Takeaway => "Takeaway",
        OrderType.Delivery => "Delivery",
        _ => tableCode ?? string.Empty,
    };

    /// <summary>The builder on this order: a held order is edited, any other gets new items (a new KOT batch, or a supplemental order once paid).</summary>
    public static OrderBuilderContext ContinueContext(int orderId, int orderNumber, OrderType type, OrderStatus status, int? tableId, string? tableCode, int guestCount) =>
        new(
            IsPacked(type) ? null : tableId,
            Label(type, tableCode),
            status == OrderStatus.Draft ? OrderBuilderMode.EditDraft : OrderBuilderMode.AppendItems,
            Math.Max(1, guestCount),
            orderId,
            orderNumber,
            type);

    public static OrderBuilderContext ContinueContext(OrderSummaryDto order) =>
        ContinueContext(order.Id, order.OrderNumber, order.OrderType, order.Status, order.TableId, order.TableCode, order.GuestCount);

    public static OrderBuilderContext ContinueContext(OrderDetailDto order) =>
        ContinueContext(order.Id, order.OrderNumber, order.OrderType, order.Status, order.TableId, order.TableCode, order.GuestCount);

    public static Task ContinueAsync(INavigationService navigation, OrderSummaryDto order) =>
        navigation.NavigateToPageAsync<OrderBuilderViewModel>(ContinueContext(order));

    /// <summary>
    /// "View": a dine-in order opens its table (the screen that acts on the order there). An order without a table opens the Orders screen on
    /// that order when the user may see it, otherwise the builder on the order, which shows what was ordered next to the new items.
    /// </summary>
    public static Task ViewAsync(INavigationService navigation, OrderSummaryDto order, bool canOpenOrdersScreen)
    {
        if (!IsPacked(order.OrderType) && order.TableId is { } tableId)
        {
            return navigation.NavigateToAsync(ModuleRegistry.Tables, tableId);
        }

        if (canOpenOrdersScreen)
        {
            return navigation.NavigateToAsync(ModuleRegistry.Orders, new OrderFocus(order.Id));
        }

        return CanContinue(order.Status) ? ContinueAsync(navigation, order) : Task.CompletedTask;
    }
}
