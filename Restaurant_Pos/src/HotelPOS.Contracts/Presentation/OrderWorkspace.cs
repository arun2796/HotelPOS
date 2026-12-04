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
    /// <summary>"KOT #001": the batch number of a visit, as the kitchen ticket shows it (AO1).</summary>
    public static string KotTitle(int batchNumber) => $"KOT #{batchNumber:000}";

    /// <summary>
    /// What is already on the order, per kitchen batch (AO2): the sent lines (not cancelled, not still a draft) and the least advanced ticket status of
    /// that batch. Read-only: these lines are never cart lines.
    /// </summary>
    public static IReadOnlyList<ExistingBatch> Batches(OrderDetailDto? order)
    {
        if (order is null)
        {
            return Array.Empty<ExistingBatch>();
        }

        return order.Items
            .Where(i => i.Status is not (OrderItemStatus.Cancelled or OrderItemStatus.Draft))
            .GroupBy(i => i.BatchNumber)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var tickets = order.Tickets.Where(t => t.BatchNumber == g.Key && t.Status != KitchenOrderStatus.Cancelled).Select(t => (KitchenOrderStatus?)t.Status).ToList();
                var status = tickets.Count > 0 ? tickets.Min() : g.Select(i => i.TicketStatus).Where(s => s is not null and not KitchenOrderStatus.Cancelled).Min();
                var lines = g.ToList();
                return new ExistingBatch(g.Key, KotTitle(g.Key), status, lines, lines.Sum(i => i.LineTotal));
            })
            .ToList();
    }

    /// <summary>Table or group, bill letter and chairs, order number, waiter: "T05 · Bill A · Chairs 1,2 · Order #1005 · Arun".</summary>
    public static string Header(OrderDetailDto? order)
    {
        if (order is null)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        var seating = !string.IsNullOrWhiteSpace(order.SeatingLabel) ? order.SeatingLabel : order.TableCode;
        if (!string.IsNullOrWhiteSpace(seating))
        {
            parts.Add(seating!);
        }

        parts.Add($"Order #{order.OrderNumber}");
        if (!string.IsNullOrWhiteSpace(order.WaiterName))
        {
            parts.Add(order.WaiterName);
        }

        return string.Join(" · ", parts);
    }

    /// <summary>The server's estimate of what is on the order now (GET orders/{id}); the bill is computed by the server when it is requested.</summary>
    public static decimal ExistingSubtotal(OrderDetailDto? order) => order?.ApproxSubtotal ?? 0m;

    /// <summary>Existing plus the new items: an estimate only (tax, discounts and charges are worked out on the bill).</summary>
    public static decimal CombinedEstimate(OrderDetailDto? order, decimal newSubtotal) => ExistingSubtotal(order) + newSubtotal;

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

/// <summary>One kitchen batch of an order as the ordering workspace shows it: "KOT #002", its ticket status, its sent lines and their subtotal.</summary>
public sealed record ExistingBatch(int BatchNumber, string Title, KitchenOrderStatus? Status, IReadOnlyList<OrderItemDto> Lines, decimal Subtotal);
