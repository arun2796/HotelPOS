using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Kitchen;

// ORD-006 / ORD-007 / KIT-006 / PRN-005. The original ticket is immutable paper: when a line that is already with the kitchen is
// cancelled or changed, a void ticket (the CANCEL or AMEND slip the station prints) is added next to it and carries one
// amendment row per changed line. The slip number is "{ticket number}-X{n}" (cancel) or "-A{n}" (amend).
public sealed class KitchenVoidTicket : BaseEntity
{
    private readonly List<KitchenOrderAmendment> _amendments = new();

    private KitchenVoidTicket()
    {
    }

    public KitchenVoidTicket(KitchenOrder ticket, string slipNumber, bool isCancel)
    {
        KitchenOrderId = ticket.Id;
        KitchenOrder = ticket;
        PreparationStationId = ticket.PreparationStationId;
        SlipNumber = slipNumber;
        IsCancel = isCancel;
    }

    public int KitchenOrderId { get; private set; }
    public KitchenOrder? KitchenOrder { get; private set; }
    public int PreparationStationId { get; private set; }
    public string SlipNumber { get; private set; } = string.Empty;

    // True when every line on the slip is a cancellation (prints "CANCEL"); false when it carries any change (prints "AMEND").
    public bool IsCancel { get; private set; }

    public IReadOnlyCollection<KitchenOrderAmendment> Amendments => _amendments;

    public KitchenOrderAmendment Add(OrderItemSnapshot item, AmendKind kind, int oldQuantity, int newQuantity, string? oldNote, string? newNote, string? reason, bool wasteRecorded, int? approvedBy, int userId, DateTime nowUtc)
    {
        var amendment = new KitchenOrderAmendment
        {
            KitchenVoidTicket = this,
            KitchenOrderId = KitchenOrderId,
            OrderItemId = item.OrderItemId,
            ItemName = item.Name,
            Kind = kind,
            OldQuantity = oldQuantity,
            NewQuantity = newQuantity,
            OldNote = oldNote,
            NewNote = newNote,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            WasteRecorded = wasteRecorded,
            ApprovedBy = approvedBy,
            CreatedAt = nowUtc,
            CreatedBy = userId,
        };
        _amendments.Add(amendment);
        return amendment;
    }
}

public readonly record struct OrderItemSnapshot(int OrderItemId, string Name);

public sealed class KitchenOrderAmendment : BaseEntity
{
    public int KitchenVoidTicketId { get; set; }
    public KitchenVoidTicket? KitchenVoidTicket { get; set; }
    public int KitchenOrderId { get; set; }
    public int OrderItemId { get; set; }

    // The dish as it was named when it changed (portion included), so the slip stays readable if the menu is edited later.
    public string ItemName { get; set; } = string.Empty;
    public AmendKind Kind { get; set; }
    public int OldQuantity { get; set; }
    public int NewQuantity { get; set; }
    public string? OldNote { get; set; }
    public string? NewNote { get; set; }
    public string? Reason { get; set; }

    // True when food that was already (being) made was written off instead of going back on the stock count (BD-21).
    public bool WasteRecorded { get; set; }
    public int? ApprovedBy { get; set; }
}
