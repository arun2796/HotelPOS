using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Kitchen;

// ORD-006 / PRN-005: the CANCEL / AMEND slip of a ticket. The original ticket stays as printed; each change to a line that is
// already with the kitchen adds a void ticket ("{ticket}-X1" for a cancel, "-A1" for an amendment) carrying the amendment rows,
// and after the save the station hears KitchenTicketAmended so a printer-only kitchen prints the slip.
internal sealed class KitchenAmendmentSlips
{
    private readonly IAppDbContext _db;
    private readonly IRealtimeNotifier _realtime;
    private readonly IClock _clock;

    public KitchenAmendmentSlips(IAppDbContext db, IRealtimeNotifier realtime, IClock clock)
    {
        _db = db;
        _realtime = realtime;
        _clock = clock;
    }

    public async Task<KitchenVoidTicket> AddAsync(
        KitchenOrder ticket,
        OrderItem item,
        AmendKind kind,
        int oldQuantity,
        int newQuantity,
        string? oldNote,
        string? newNote,
        string? reason,
        bool wasteRecorded,
        int? approvedBy,
        int userId,
        CancellationToken cancellationToken)
    {
        var isCancel = kind == AmendKind.Cancel;
        var existing = await _db.KitchenVoidTickets.CountAsync(v => v.KitchenOrderId == ticket.Id, cancellationToken)
            + _db.KitchenVoidTickets.Local.Count(v => v.KitchenOrderId == ticket.Id && v.Id == 0);
        var number = $"{ticket.TicketNumber}-{(isCancel ? "X" : "A")}{existing + 1}";
        var now = _clock.UtcNow;
        var slip = new KitchenVoidTicket(ticket, number, isCancel) { CreatedAt = now, CreatedBy = userId };
        slip.Add(new OrderItemSnapshot(item.Id, item.DisplayName), kind, oldQuantity, newQuantity, oldNote, newNote, reason, wasteRecorded, approvedBy, userId, now);
        _db.KitchenVoidTickets.Add(slip);
        return slip;
    }

    // Call after the save (the slip has its id then).
    public Task PublishAsync(KitchenVoidTicket slip, KitchenOrder ticket, Order order, AmendKind kind) =>
        _realtime.PublishAsync(HubEvents.KitchenTicketAmended, new KitchenTicketAmendedEvent
        {
            OccurredAtUtc = _clock.UtcNow,
            EntityId = ticket.Id,
            EntityVersion = RowVersions.Encode(ticket.RowVersion),
            TicketId = ticket.Id,
            TicketNumber = ticket.TicketNumber,
            OrderId = order.Id,
            TableCode = ticket.TableLabelAtCreate ?? OrderChannels.TableLabel(order.OrderType, order.OrderNumber, order.Table?.Code),
            StationId = ticket.PreparationStationId,
            VoidTicketId = slip.Id,
            SlipNumber = slip.SlipNumber,
            Kind = kind,
        }, KitchenAudiences.Monitoring(ticket.PreparationStationId, order.WaiterId), CancellationToken.None);
}
