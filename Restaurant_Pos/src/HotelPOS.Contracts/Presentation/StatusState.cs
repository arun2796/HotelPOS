using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Presentation;

/// <summary>
/// The twelve semantic states of the design system (UX9, UIX-012). Each has one colour family in both clients:
/// desktop <c>Brush.Status.{State}</c> / <c>Brush.StatusSoft.{State}</c> / <c>Brush.StatusText.{State}</c> (Themes/Tokens.*.xaml)
/// and web <c>--st-{slug}</c> / <c>--st-{slug}-soft</c> / <c>--st-{slug}-text</c> (wwwroot/css/tokens.css). A state is never shown by
/// colour alone: <see cref="StatusStates.Display"/> gives every one a label and an icon.
/// </summary>
public enum StatusState
{
    Available,
    Occupied,
    Reserved,
    Preparing,
    Ready,
    PaymentPending,
    PartiallyPaid,
    Completed,
    Cleaning,
    OutOfService,
    Offline,
    Error,
}

/// <summary>
/// Maps the domain enums (table, chair, order, ticket, payment, bill, reservation) onto the twelve <see cref="StatusState"/>s and gives
/// each state its default label and icon. <see cref="StatusPresentation"/> stays the source of wording and tone; this class only
/// answers "which semantic colour family does this status belong to". A status with no semantic state (Draft, Cancelled, ...)
/// returns null and the clients fall back to the tone colours.
/// </summary>
public static class StatusStates
{
    /// <summary>Default label, tone, icon and fill of a state, for chips that are given only a state.</summary>
    public static StatusDisplay Display(StatusState state) => state switch
    {
        StatusState.Available => new("Available", StatusTone.Success, "circle"),
        StatusState.Occupied => new("Occupied", StatusTone.Info, "users"),
        StatusState.Reserved => new("Reserved", StatusTone.Info, "calendar"),
        StatusState.Preparing => new("Preparing", StatusTone.Warning, "flame"),
        StatusState.Ready => new("Ready", StatusTone.Success, "check", StatusFill.Solid),
        StatusState.PaymentPending => new("Payment pending", StatusTone.Billing, "clock"),
        StatusState.PartiallyPaid => new("Partially paid", StatusTone.Billing, "pie"),
        StatusState.Completed => new("Completed", StatusTone.Success, "check"),
        StatusState.Cleaning => new("Cleaning", StatusTone.Neutral, "sparkles"),
        StatusState.OutOfService => new("Out of service", StatusTone.Neutral, "ban"),
        StatusState.Offline => StatusPresentation.Offline,
        StatusState.Error => new("Error", StatusTone.Danger, "alert"),
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unmapped status state."),
    };

    /// <summary>The css token slug: <c>--st-{slug}</c>. OutOfService keeps the older <c>--st-out</c> name.</summary>
    public static string Slug(StatusState state) => state switch
    {
        StatusState.PaymentPending => "payment-pending",
        StatusState.PartiallyPaid => "partially-paid",
        StatusState.OutOfService => "out",
        _ => state.ToString().ToLowerInvariant(),
    };

    public static StatusState? Of(TableStatus status) => status switch
    {
        TableStatus.Available => StatusState.Available,
        TableStatus.Occupied or TableStatus.Ordering => StatusState.Occupied,
        TableStatus.Preparing => StatusState.Preparing,
        TableStatus.Ready => StatusState.Ready,
        TableStatus.Billing => StatusState.PaymentPending,
        TableStatus.OutOfService => StatusState.OutOfService,
        TableStatus.Cleaning => StatusState.Cleaning,
        _ => null,
    };

    public static StatusState? Of(ChairStatus status) => status switch
    {
        ChairStatus.Free => StatusState.Available,
        ChairStatus.Occupied => StatusState.Occupied,
        ChairStatus.AwaitingBill => StatusState.PaymentPending,
        ChairStatus.Cleaning => StatusState.Cleaning,
        ChairStatus.Reserved => StatusState.Reserved,
        ChairStatus.PaidSeated => StatusState.Completed,
        _ => null,
    };

    public static StatusState? Of(OrderStatus status) => status switch
    {
        OrderStatus.Preparing => StatusState.Preparing,
        OrderStatus.Ready => StatusState.Ready,
        OrderStatus.BillRequested or OrderStatus.Billed => StatusState.PaymentPending,
        OrderStatus.Paid or OrderStatus.Completed => StatusState.Completed,
        _ => null,
    };

    public static StatusState? Of(KitchenOrderStatus status) => status switch
    {
        KitchenOrderStatus.Accepted or KitchenOrderStatus.Preparing => StatusState.Preparing,
        KitchenOrderStatus.Ready => StatusState.Ready,
        KitchenOrderStatus.Completed => StatusState.Completed,
        _ => null,
    };

    public static StatusState? Of(PaymentStatus status) => status switch
    {
        PaymentStatus.Pending => StatusState.PaymentPending,
        PaymentStatus.PartiallyPaid => StatusState.PartiallyPaid,
        PaymentStatus.Paid => StatusState.Completed,
        _ => null,
    };

    public static StatusState? Of(BillStatus status) => status switch
    {
        BillStatus.Finalized => StatusState.PaymentPending,
        BillStatus.Settled => StatusState.Completed,
        _ => null,
    };

    public static StatusState? Of(ReservationStatus status) => status switch
    {
        ReservationStatus.Booked => StatusState.Reserved,
        _ => null,
    };

    /// <summary>Wording of a chair for chips (chairs have no entry in <see cref="StatusPresentation"/>).</summary>
    public static StatusDisplay For(ChairStatus status) => status switch
    {
        ChairStatus.Free => new("Free", StatusTone.Success, "circle"),
        ChairStatus.Occupied => new("Occupied", StatusTone.Info, "users"),
        ChairStatus.AwaitingBill => new("Awaiting bill", StatusTone.Billing, "receipt"),
        ChairStatus.Cleaning => new("Cleaning", StatusTone.Neutral, "sparkles"),
        ChairStatus.Reserved => new("Reserved", StatusTone.Info, "calendar"),
        ChairStatus.PaidSeated => new("Paid, seated", StatusTone.Success, "check"),
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, $"{nameof(ChairStatus)}.{status} has no status presentation."),
    };

    /// <summary>
    /// Words, tone, icon and state of any supported status enum value (the enums above plus the other <see cref="StatusPresentation"/>
    /// enums, which have no semantic state). Returns null for a type it does not know.
    /// </summary>
    public static (StatusDisplay Display, StatusState? State)? Resolve(object? status) => status switch
    {
        TableStatus s => (StatusPresentation.For(s), Of(s)),
        ChairStatus s => (For(s), Of(s)),
        OrderStatus s => (StatusPresentation.For(s), Of(s)),
        KitchenOrderStatus s => (StatusPresentation.For(s), Of(s)),
        PaymentStatus s => (StatusPresentation.For(s), Of(s)),
        BillStatus s => (StatusPresentation.For(s), Of(s)),
        ReservationStatus s => (StatusPresentation.For(s), Of(s)),
        OrderItemStatus s => (StatusPresentation.For(s), null),
        PaymentRecordStatus s => (StatusPresentation.For(s), null),
        CashShiftStatus s => (StatusPresentation.For(s), null),
        BusinessDayStatus s => (StatusPresentation.For(s), null),
        BackupStatus s => (StatusPresentation.For(s), null),
        OrderType s => (StatusPresentation.For(s), null),
        StatusDisplay d => (d, Of(d)),
        StatusState s => (Display(s), s),
        _ => null,
    };

    private static readonly Lazy<IReadOnlyDictionary<StatusDisplay, StatusState>> ByDisplay = new(BuildReverseMap);

    /// <summary>
    /// The state a ready-made <see cref="StatusDisplay"/> belongs to, so a view that only holds the display (view models expose
    /// <c>OrderDisplay</c>, <c>Display</c>, ...) still gets the semantic colours. A display two states claim, or one with no state, gives null.
    /// </summary>
    public static StatusState? Of(StatusDisplay display) =>
        ByDisplay.Value.TryGetValue(display, out var state) ? state : null;

    private static IReadOnlyDictionary<StatusDisplay, StatusState> BuildReverseMap()
    {
        var map = new Dictionary<StatusDisplay, StatusState>();
        var ambiguous = new HashSet<StatusDisplay>();

        void Add(StatusDisplay display, StatusState? state)
        {
            if (state is null)
            {
                // A display some enum shows without a state must not borrow another enum's state.
                ambiguous.Add(display);
                return;
            }

            if (map.TryGetValue(display, out var existing) && existing != state)
            {
                ambiguous.Add(display);
                return;
            }

            map[display] = state.Value;
        }

        foreach (var s in Enum.GetValues<TableStatus>()) Add(StatusPresentation.For(s), Of(s));
        foreach (var s in Enum.GetValues<ChairStatus>()) Add(For(s), Of(s));
        foreach (var s in Enum.GetValues<OrderStatus>()) Add(StatusPresentation.For(s), Of(s));
        foreach (var s in Enum.GetValues<KitchenOrderStatus>()) Add(StatusPresentation.For(s), Of(s));
        foreach (var s in Enum.GetValues<PaymentStatus>()) Add(StatusPresentation.For(s), Of(s));
        foreach (var s in Enum.GetValues<BillStatus>()) Add(StatusPresentation.For(s), Of(s));
        foreach (var s in Enum.GetValues<ReservationStatus>()) Add(StatusPresentation.For(s), Of(s));
        foreach (var s in Enum.GetValues<OrderItemStatus>()) Add(StatusPresentation.For(s), null);
        foreach (var s in Enum.GetValues<PaymentRecordStatus>()) Add(StatusPresentation.For(s), null);
        foreach (var s in Enum.GetValues<CashShiftStatus>()) Add(StatusPresentation.For(s), null);
        foreach (var s in Enum.GetValues<BusinessDayStatus>()) Add(StatusPresentation.For(s), null);
        foreach (var s in Enum.GetValues<BackupStatus>()) Add(StatusPresentation.For(s), null);
        foreach (var s in Enum.GetValues<OrderType>()) Add(StatusPresentation.For(s), null);
        Add(StatusPresentation.Offline, StatusState.Offline);

        foreach (var display in ambiguous)
        {
            map.Remove(display);
        }

        return map;
    }
}
