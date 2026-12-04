using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Security;

// Phase 12 (SEC-008): the action lists. Pure functions of the DTO the user is already allowed to read plus the caller's permissions, so the
// same rules that the clients used to copy are in one place. Approximations are listed in evidence/p12-notes.md (not re-checked per line item).
internal static class Capabilities
{
    private static readonly OrderStatus[] AddableStatuses = { OrderStatus.Submitted, OrderStatus.Accepted, OrderStatus.Preparing, OrderStatus.Ready, OrderStatus.Served };
    private static readonly OrderStatus[] CancellableStatuses = { OrderStatus.Draft, OrderStatus.Submitted, OrderStatus.Accepted, OrderStatus.Preparing, OrderStatus.Ready };
    private static readonly OrderStatus[] LineStatuses = { OrderStatus.Submitted, OrderStatus.Accepted, OrderStatus.Preparing, OrderStatus.Ready };

    public static CapabilitiesDto ForOrder(OrderDetailDto order, ICurrentUser user, bool lockedByOther)
    {
        var actions = new List<string>();
        var takesOrders = user.HasPermission(Permissions.OrdersCreate);
        var mayEditAny = user.HasPermission(Permissions.OrdersEditAny);

        // CanModify = owner, orders.edit.any or "any waiter may edit" (OrderSteps.CanModifyAsync); the edit lock holds unless the caller may edit any order.
        var edit = takesOrders && order.CanModify && (!lockedByOther || mayEditAny);
        var activeChairs = order.Chairs.Count(c => c.IsActive);
        var owner = order.WaiterId == user.UserId;

        if (edit && AddableStatuses.Contains(order.Status))
        {
            actions.Add(OrderActions.AddItems);
            actions.Add(OrderActions.Combine);
        }

        if (edit && CancellableStatuses.Contains(order.Status))
        {
            actions.Add(OrderActions.Cancel);
        }

        if (edit && LineStatuses.Contains(order.Status))
        {
            actions.Add(OrderActions.CancelItem);
            actions.Add(OrderActions.AmendItem);
        }

        if (edit && activeChairs > 1)
        {
            actions.Add(OrderActions.ReleaseChair);
        }

        // FPG-KITCHEN (BD-04b): pickup is not an order edit. It follows PickupPolicy (the owner or a manager, ServeOrder enforces the same), so a
        // PAID order whose food is still on the pass (not CanModify any more) still offers Serve.
        if (takesOrders && user.HasPermission(Permissions.KitchenPickup)&& (owner || mayEditAny) && order.Tickets.Any(t => t.Status == KitchenOrderStatus.Ready))
        {
            actions.Add(OrderActions.Serve);
        }

        if (takesOrders && order.Bill is null && order.Status is OrderStatus.Served or OrderStatus.Ready)
        {
            actions.Add(OrderActions.RequestBill);
        }

        if (takesOrders && order.Status == OrderStatus.BillRequested && (owner || user.HasPermission(Permissions.BillingOperate)))
        {
            actions.Add(OrderActions.WithdrawBill);
        }

        if (takesOrders && order.Status is OrderStatus.Paid or OrderStatus.Completed)
        {
            if (order.TableId is null || activeChairs > 0)
            {
                actions.Add(OrderActions.AddSupplemental);
            }

            if (activeChairs > 0 && (owner || mayEditAny))
            {
                actions.Add(OrderActions.MarkDeparted);
            }
        }

        return new CapabilitiesDto { EntityType = "Order", EntityId = order.Id, Actions = actions };
    }

    public static CapabilitiesDto ForBill(BillDetailDto bill, ICurrentUser user, DateTime nowUtc)
    {
        var actions = new List<string>();
        var operate = user.HasPermission(Permissions.BillingOperate);
        var heldByOther = bill.ClaimedByUser is not null && !bill.IsClaimedByMe && bill.ClaimExpiresAtUtc is { } until && until > nowUtc;
        var open = bill.Status == BillStatus.Open;
        var pending = bill.Status is BillStatus.Open or BillStatus.Finalized;
        var netPaid = bill.PaidAmount - bill.RefundedAmount;

        if (operate && pending && !heldByOther && !bill.IsClaimedByMe)
        {
            actions.Add(BillActions.Claim);
        }

        if (operate && bill.IsClaimedByMe)
        {
            actions.Add(BillActions.Release);
        }

        if (open && !heldByOther)
        {
            if (user.HasPermission(Permissions.BillingDiscount))
            {
                actions.Add(BillActions.Discount);
            }

            if (operate)
            {
                actions.Add(BillActions.Customer);
                actions.Add(BillActions.Finalize);
                actions.Add(BillActions.Split);
            }
        }

        if (operate && pending && !heldByOther && bill.BalanceDue > 0)
        {
            actions.Add(BillActions.Pay);
        }

        if (operate && bill.Status == BillStatus.Settled)
        {
            actions.Add(BillActions.Close);
        }

        if (user.HasPermission(Permissions.PrintInvoice) && bill.Status != BillStatus.Voided)
        {
            actions.Add(BillActions.Print);
        }

        // Destructive actions: the permission holder acts directly; billing.operate may start one that a manager approves.
        void Destructive(bool possible, string action, string permission)
        {
            if (!possible)
            {
                return;
            }

            if (user.HasPermission(permission))
            {
                actions.Add(action);
            }
            else if (operate)
            {
                actions.Add(action + BillActions.ApprovalSuffix);
            }
        }

        Destructive(bill.Status != BillStatus.Voided && netPaid <= 0, BillActions.Void, Permissions.BillingVoid);
        Destructive(bill.Status == BillStatus.Finalized && bill.PaidAmount <= 0, BillActions.Reopen, Permissions.BillingVoid);
        Destructive(bill.Status is BillStatus.Settled or BillStatus.Finalized && netPaid > 0, BillActions.Refund, Permissions.BillingRefund);
        Destructive(bill.Status == BillStatus.Finalized && bill.PaidAmount > 0, BillActions.ReversePayment, Permissions.BillingRefund);

        return new CapabilitiesDto { EntityType = "Bill", EntityId = bill.Id, Actions = actions };
    }
}
