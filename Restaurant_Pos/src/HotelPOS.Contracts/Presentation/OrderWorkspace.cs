using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;

namespace HotelPOS.Contracts.Presentation;

/// <summary>
/// The words both clients use when items are added to an order that already exists (AO2, AO3, ORD-010): why the server would not
/// take them and what the waiter can do next. One place, so Windows and Android say the same thing.
/// </summary>
public static class OrderWorkspace
{
    /// <summary>The refusals of an append that the builder handles itself (the cart is kept in every case).</summary>
    public static bool IsAppendRefusal(string? code) =>
        code is ErrorCodes.ConcurrencyConflict or ErrorCodes.OrderLocked or ErrorCodes.WithdrawBillFirst or ErrorCodes.InvoiceFinalized or ErrorCodes.OrderPaid;

    /// <summary>A paid (or part paid) order takes new items only as a supplemental order (AO3).</summary>
    public static bool TakesSupplementalOrder(OrderDetailDto? order) => order?.Status is OrderStatus.Paid or OrderStatus.Completed;

    /// <summary>"Bill A+" for a party with a bill letter, otherwise "a new bill".</summary>
    public static string SupplementalLabel(OrderDetailDto? order) =>
        string.IsNullOrWhiteSpace(order?.BillLetter) ? "a new bill" : $"Bill {order!.BillLetter}+";

    public static string SupplementalSendText(OrderDetailDto? order) =>
        string.IsNullOrWhiteSpace(order?.BillLetter) ? "Send as a new bill" : $"Send as Bill {order!.BillLetter}+";

    /// <summary>What the waiter reads after an append was refused. <paramref name="serverMessage"/> is used for a lock (it names who holds it).</summary>
    public static string DescribeAppendRefusal(string? code, AppendConflictDto? conflict, OrderDetailDto? order, string? serverMessage)
    {
        var number = order is { OrderNumber: > 0 } ? $"Order #{order.OrderNumber}" : "This order";
        return code switch
        {
            ErrorCodes.ConcurrencyConflict =>
                $"{number} was changed on another device{(conflict is { CurrentItemsCount: > 0 } c ? $" (it now has {c.CurrentItemsCount} items)" : string.Empty)}. "
                + "Nothing was added; your new items are kept. Review them and send again.",
            ErrorCodes.WithdrawBillFirst =>
                $"The bill for {number} was requested. Withdraw the bill request (with a reason) to add items; your new items are kept.",
            ErrorCodes.InvoiceFinalized =>
                "The invoice of this order is final. A manager must reopen the bill before items can be added; your new items are kept.",
            ErrorCodes.OrderPaid =>
                $"{number} is paid. Send the new items as a supplemental order ({SupplementalLabel(order)}); your new items are kept.",
            ErrorCodes.OrderLocked =>
                string.IsNullOrWhiteSpace(serverMessage) ? "Another user is editing this order. Try again in a moment; your new items are kept." : $"{serverMessage} Your new items are kept.",
            _ => serverMessage ?? "The items could not be added.",
        };
    }
}
