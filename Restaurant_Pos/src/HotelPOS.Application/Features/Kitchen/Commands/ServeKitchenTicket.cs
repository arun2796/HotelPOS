using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Kitchen.Commands;

// The kitchen screen's "Served" tap: the cook gives the Ready food out (to the guest, the waiter or the counter) and clears the
// ticket in one step. Dine-in and takeaway alike. Needs kitchen.operate, which Admin never holds, so the Admin Kitchen Display
// stays read-only. Recorded as PickupKind.KitchenServed so it is never mistaken for a waiter pickup or a counter handover.
public sealed record ServeKitchenTicketCommand(int Id) : ICommand<KitchenTicketDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.KitchenOperate;
}

internal sealed class ServeKitchenTicketHandler : ICommandHandler<ServeKitchenTicketCommand, KitchenTicketDto>
{
    private readonly KitchenTickets _tickets;

    public ServeKitchenTicketHandler(KitchenTickets tickets)
    {
        _tickets = tickets;
    }

    public Task<Result<KitchenTicketDto>> Handle(ServeKitchenTicketCommand command, CancellationToken cancellationToken) =>
        _tickets.ChangeIdempotentAsync(
            command.Id,
            AuditActions.KitchenTicketServed,
            status => status == KitchenOrderStatus.Completed,
            (t, user, now) => t.Complete(user, now, PickupKind.KitchenServed),
            cancellationToken,
            audit: t => new { t.TicketNumber, t.Status, Order = t.Order!.OrderNumber, t.PickupKind });
}
