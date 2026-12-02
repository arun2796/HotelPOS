using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Orders;

// One order put together with another (FLR-007, MT7). The source order stays on record (cancelled, pointing at the target) so its
// number, its KOTs and who did it remain readable; rows are never deleted.
public sealed class OrderConsolidation : BaseEntity
{
    private OrderConsolidation()
    {
    }

    public OrderConsolidation(int sourceOrderId, int targetOrderId, int byUserId, string reason, int itemsMoved, int ticketsMoved, DateTime atUtc)
    {
        SourceOrderId = sourceOrderId;
        TargetOrderId = targetOrderId;
        ByUserId = byUserId;
        Reason = reason.Trim();
        ItemsMoved = itemsMoved;
        TicketsMoved = ticketsMoved;
        AtUtc = atUtc;
    }

    public int SourceOrderId { get; private set; }
    public int TargetOrderId { get; private set; }
    public int ByUserId { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public int ItemsMoved { get; private set; }
    public int TicketsMoved { get; private set; }
    public DateTime AtUtc { get; private set; }
}
