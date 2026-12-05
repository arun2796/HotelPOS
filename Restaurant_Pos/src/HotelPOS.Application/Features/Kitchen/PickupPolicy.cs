using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Application.Features.Kitchen;

// KIT-003 / SEC-005: who may confirm that a Ready ticket was picked up. The waiter who owns the order, or a manager. Never
// Admin (read-only monitoring), Cashier or Kitchen. One rule for the per-ticket confirm and the bulk "serve" of an order.
// originWaiterId (owner decision 2026-12-05, counter combine): a ticket that came over with an order combined into another waiter's order
// is still carried by the waiter who ordered it (its KOT header names their table), so that waiter may confirm that ticket too.
internal static class PickupPolicy
{
    public const string DeniedMessage = "Only the waiter who owns this order, or a manager, can confirm pickup.";

    public static bool CanConfirm(ICurrentUser user, Order order, int? originWaiterId = null) =>
        user.HasPermission(Permissions.KitchenPickup)
        && (user.HasPermission(Permissions.OrdersEditAny) || IsWaiterOf(user, order, originWaiterId));

    // A manager confirming food that is not theirs is recorded as an override, not as a waiter pickup.
    public static HotelPOS.Contracts.Enums.PickupKind KindFor(ICurrentUser user, Order order, int? originWaiterId = null) =>
        !user.HasPermission(Permissions.OrdersEditAny) && IsWaiterOf(user, order, originWaiterId)
            ? HotelPOS.Contracts.Enums.PickupKind.WaiterPickup
            : HotelPOS.Contracts.Enums.PickupKind.ManagerOverride;

    private static bool IsWaiterOf(ICurrentUser user, Order order, int? originWaiterId) =>
        user.UserId is { } id && (order.WaiterId == id || originWaiterId == id);
}
