using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Presentation;

/// <summary>
/// Colour family of a status. Both clients map a tone to their own brushes / CSS variables (Phase 21 design system).
/// Billing (owner palette 2026-12-05) is the purple of every bill-related state (bill requested, awaiting payment, unpaid,
/// partially paid): desktop Brush.Billing / BillingSoft / BillingText, web --billing / -soft / -text and the .billing class.
/// It is the last member so the integer values of the older tones never change.
/// </summary>
public enum StatusTone
{
    Neutral,
    Info,
    Success,
    Warning,
    Danger,
    Billing,
}

/// <summary>Soft = tinted background with tone text; Solid = tone-coloured background with white text.</summary>
public enum StatusFill
{
    Soft,
    Solid,
}

/// <summary>
/// What a status looks like: the words, the tone, a stable icon name ("check", "clock", "flame", ...) that each client maps
/// to a glyph, and the fill. Colour is never the only signal, so every status carries an icon and a label.
/// </summary>
public readonly record struct StatusDisplay(string Label, StatusTone Tone, string Icon, StatusFill Fill = StatusFill.Soft);

/// <summary>
/// The single status map (docs/design/design-system-plan.md section 4): every enum the UI shows as a badge, chip or tile maps
/// to one <see cref="StatusDisplay"/> here. The switches are exhaustive on purpose: a new enum member throws until it is
/// mapped, which the status presentation tests catch.
/// </summary>
public static class StatusPresentation
{
    public const string SentToKitchen = "Sent to kitchen";

    /// <summary>A ticket past the "late" threshold, or a table whose ticket is late.</summary>
    public static readonly StatusDisplay Delayed = new("Delayed", StatusTone.Danger, "alert");

    public static readonly StatusDisplay Connected = new("Connected", StatusTone.Success, "check");
    public static readonly StatusDisplay Connecting = new("Connecting", StatusTone.Warning, "refresh");
    public static readonly StatusDisplay Reconnecting = new("Reconnecting", StatusTone.Warning, "refresh");
    public static readonly StatusDisplay Syncing = new("Syncing", StatusTone.Info, "refresh");
    public static readonly StatusDisplay Offline = new("Offline", StatusTone.Danger, "wifi-off");

    public static StatusDisplay For(OrderStatus status) => status switch
    {
        OrderStatus.Draft => new("Draft", StatusTone.Neutral, "pencil"),
        OrderStatus.Submitted => new(SentToKitchen, StatusTone.Info, "send"),
        OrderStatus.Accepted => new("Accepted", StatusTone.Info, "check"),
        OrderStatus.Preparing => new("Preparing", StatusTone.Warning, "flame"),
        OrderStatus.Ready => new("Ready", StatusTone.Success, "check", StatusFill.Solid),
        OrderStatus.Served => new("Served", StatusTone.Info, "utensils"),
        OrderStatus.BillRequested => new("Bill requested", StatusTone.Billing, "receipt"),
        OrderStatus.Billed => new("Awaiting payment", StatusTone.Billing, "clock"),
        OrderStatus.Paid => new("Paid", StatusTone.Success, "check", StatusFill.Solid),
        OrderStatus.Completed => new("Completed", StatusTone.Success, "check", StatusFill.Solid),
        OrderStatus.Cancelled => new("Cancelled", StatusTone.Danger, "ban"),
        _ => throw Unmapped(status),
    };

    // Client UAT 2026-12-09: the payment badge of an order, beside its kitchen badge.
    public static StatusDisplay For(OrderPaymentState state) => state switch
    {
        OrderPaymentState.Unpaid => new("Unpaid", StatusTone.Billing, "clock"),
        OrderPaymentState.BillRequested => new("Bill requested", StatusTone.Billing, "receipt"),
        OrderPaymentState.PartiallyPaid => new("Partially paid", StatusTone.Billing, "pie"),
        OrderPaymentState.Paid => new("Paid", StatusTone.Success, "check", StatusFill.Solid),
        OrderPaymentState.Refunded => new("Refunded", StatusTone.Info, "undo"),
        _ => throw Unmapped(state),
    };

    // Where the food is. A dine-in is served at the table; a takeaway is collected at the counter; a delivery goes with the rider.
    public static StatusDisplay For(OrderFulfillmentState state, OrderType type = OrderType.Takeaway) => state switch
    {
        OrderFulfillmentState.None => new("Not sent", StatusTone.Neutral, "pencil"),
        OrderFulfillmentState.Pending => new("Pending", StatusTone.Warning, "clock"),
        OrderFulfillmentState.AwaitingCollection => type switch
        {
            OrderType.DineIn => new("Ready to serve", StatusTone.Success, "check", StatusFill.Solid),
            OrderType.Delivery => new("Awaiting rider", StatusTone.Success, "truck", StatusFill.Solid),
            _ => new("Awaiting collection", StatusTone.Success, "shopping-bag", StatusFill.Solid),
        },
        OrderFulfillmentState.HandedOver => type == OrderType.DineIn
            ? new("Served", StatusTone.Neutral, "utensils")
            : new("Handed over", StatusTone.Neutral, "check"),
        _ => throw Unmapped(state),
    };

    // The kitchen badge of a whole order (OrderSummaryDto.KitchenStatus): null = nothing needed the kitchen.
    public static StatusDisplay ForOrderKitchen(KitchenOrderStatus? status, OrderType type) => status switch
    {
        null => new("No kitchen items", StatusTone.Neutral, "circle"),
        KitchenOrderStatus.New => new("Sent to kitchen", StatusTone.Info, "send"),
        KitchenOrderStatus.Completed => type == OrderType.DineIn
            ? new("Served", StatusTone.Neutral, "utensils")
            : new("Handed over", StatusTone.Neutral, "check"),
        { } s => For(s),
    };

    public static StatusDisplay For(OrderType type) => type switch
    {
        OrderType.Takeaway => new("Takeaway", StatusTone.Warning, "shopping-bag"),
        OrderType.Delivery => new("Delivery", StatusTone.Success, "truck"),
        _ => new("Dine-in", StatusTone.Info, "utensils"),
    };

    public static StatusDisplay For(ReservationStatus status) => status switch
    {
        ReservationStatus.Booked => new("Booked", StatusTone.Info, "calendar"),
        ReservationStatus.Seated => new("Seated", StatusTone.Success, "check", StatusFill.Solid),
        ReservationStatus.Cancelled => new("Cancelled", StatusTone.Danger, "ban"),
        ReservationStatus.NoShow => new("No-show", StatusTone.Warning, "alert"),
        // Phase 4 added AutoReleased (the hold ran out) but no wording; without it the reverse map of StatusStates threw for every chip (found in Phase 19).
        ReservationStatus.AutoReleased => new("Released", StatusTone.Neutral, "clock"),
        _ => throw Unmapped(status),
    };

    public static StatusDisplay For(KitchenOrderStatus status) => status switch
    {
        KitchenOrderStatus.New => new("New", StatusTone.Info, "bell"),
        // Only a persisted legacy value since KT1 (Accept starts cooking): shown as what it is, cooking.
        KitchenOrderStatus.Accepted => new("Preparing", StatusTone.Warning, "flame"),
        KitchenOrderStatus.Preparing => new("Preparing", StatusTone.Warning, "flame"),
        KitchenOrderStatus.Ready => new("Ready", StatusTone.Success, "check", StatusFill.Solid),
        KitchenOrderStatus.Completed => new("Picked", StatusTone.Success, "utensils"),
        KitchenOrderStatus.Cancelled => new("Cancelled", StatusTone.Danger, "ban"),
        _ => throw Unmapped(status),
    };

    public static StatusDisplay For(OrderItemStatus status) => status switch
    {
        OrderItemStatus.Draft => new("Not sent", StatusTone.Neutral, "pencil"),
        OrderItemStatus.Sent => new(SentToKitchen, StatusTone.Info, "send"),
        OrderItemStatus.Cancelled => new("Cancelled", StatusTone.Danger, "ban"),
        _ => throw Unmapped(status),
    };

    /// <summary>Available is the soft success fill and Ready the solid one, so the two greens stay apart (D8).</summary>
    public static StatusDisplay For(TableStatus status) => status switch
    {
        TableStatus.Available => new("Available", StatusTone.Success, "circle"),
        TableStatus.Occupied => new("Occupied", StatusTone.Info, "users"),
        TableStatus.Ordering => new("Ordering", StatusTone.Info, "pencil"),
        TableStatus.Preparing => new("Preparing", StatusTone.Warning, "flame"),
        TableStatus.Ready => new("Ready", StatusTone.Success, "check", StatusFill.Solid),
        TableStatus.Billing => new("Bill requested", StatusTone.Billing, "receipt"),
        TableStatus.OutOfService => new("Out of service", StatusTone.Neutral, "ban"),
        TableStatus.Cleaning => new("Cleaning", StatusTone.Neutral, "sparkles"),
        _ => throw Unmapped(status),
    };

    public static StatusDisplay For(BillStatus status) => status switch
    {
        BillStatus.Open => new("Open", StatusTone.Info, "receipt"),
        BillStatus.Finalized => new("Awaiting payment", StatusTone.Billing, "clock"),
        BillStatus.Settled => new("Paid", StatusTone.Success, "check"),
        BillStatus.Voided => new("Voided", StatusTone.Danger, "ban"),
        _ => throw Unmapped(status),
    };

    public static StatusDisplay For(PaymentStatus status) => status switch
    {
        PaymentStatus.Pending => new("Unpaid", StatusTone.Billing, "clock"),
        PaymentStatus.PartiallyPaid => new("Partially paid", StatusTone.Billing, "pie"),
        PaymentStatus.Paid => new("Paid", StatusTone.Success, "check"),
        PaymentStatus.Refunded => new("Refunded", StatusTone.Info, "undo"),
        PaymentStatus.Cancelled => new("Cancelled", StatusTone.Danger, "ban"),
        _ => throw Unmapped(status),
    };

    public static StatusDisplay For(PaymentRecordStatus status) => status switch
    {
        PaymentRecordStatus.Completed => new("Received", StatusTone.Success, "check"),
        PaymentRecordStatus.Refunded => new("Refunded", StatusTone.Info, "undo"),
        PaymentRecordStatus.Voided => new("Voided", StatusTone.Danger, "ban"),
        _ => throw Unmapped(status),
    };

    public static StatusDisplay For(CashShiftStatus status) => status switch
    {
        CashShiftStatus.Open => new("Open", StatusTone.Success, "circle"),
        CashShiftStatus.HandedOver => new("Handed over", StatusTone.Info, "swap"),
        CashShiftStatus.Closed => new("Closed", StatusTone.Neutral, "lock"),
        CashShiftStatus.ForceClosed => new("Force-closed", StatusTone.Warning, "alert"),
        _ => throw Unmapped(status),
    };

    public static StatusDisplay For(BusinessDayStatus status) => status switch
    {
        BusinessDayStatus.Closed => new("Closed", StatusTone.Neutral, "lock"),
        BusinessDayStatus.Reopened => new("Reopened", StatusTone.Warning, "undo"),
        _ => throw Unmapped(status),
    };

    public static StatusDisplay For(BackupStatus status) => status switch
    {
        BackupStatus.Running => new("Running", StatusTone.Info, "refresh"),
        BackupStatus.Succeeded => new("Succeeded", StatusTone.Success, "check"),
        BackupStatus.Failed => new("Failed", StatusTone.Danger, "alert"),
        _ => throw Unmapped(status),
    };

    private static ArgumentOutOfRangeException Unmapped<T>(T status) where T : struct, Enum =>
        new(nameof(status), status, $"{typeof(T).Name}.{status} has no status presentation; add it to StatusPresentation.");
}
