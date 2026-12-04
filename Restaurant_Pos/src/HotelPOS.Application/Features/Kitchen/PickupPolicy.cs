using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Application.Features.Kitchen;

// KIT-003 / SEC-005: who may confirm that a Ready ticket was picked up. The waiter who owns the order, or a manager. Never
// Admin (read-only monitoring), Cashier or Kitchen. One rule for the per-ticket confirm and the bulk "serve" of an order.
internal static class PickupPolicy
{
    public const string DeniedMessage = "Only the waiter who owns this order, or a manager, can confirm pickup.";

    public static bool CanConfirm(ICurrentUser user, Order order) =>
        user.HasPermission(Permissions.KitchenPickup)
        && (user.HasPermission(Permissions.OrdersEditAny) || (user.UserId is { } id && order.WaiterId == id));

    // A manager confirming food that is not theirs is recorded as an override, not as a waiter pickup.
    public static HotelPOS.Contracts.Enums.PickupKind KindFor(ICurrentUser user, Order order) =>
        !user.HasPermission(Permissions.OrdersEditAny) && user.UserId is { } id && order.WaiterId == id
            ? HotelPOS.Contracts.Enums.PickupKind.WaiterPickup
            : HotelPOS.Contracts.Enums.PickupKind.ManagerOverride;
}
