using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;

namespace HotelPOS.Application.Features.Kitchen.Commands;

// Pickup confirmation (KIT-003, SEC-005): the waiter who owns the order, or a manager (see PickupPolicy). Kitchen, Cashier and
// read-only Admin sessions cannot mark tickets picked on a waiter's behalf; a counter handover is HandoverKitchenTicketCommand.
public sealed record CompleteKitchenTicketCommand(int Id) : ICommand<KitchenTicketDto>, IAuditedCommand;

internal sealed class CompleteKitchenTicketHandler : ICommandHandler<CompleteKitchenTicketCommand, KitchenTicketDto>
{
    private readonly KitchenTickets _tickets;
    private readonly ICurrentUser _currentUser;

    public CompleteKitchenTicketHandler(KitchenTickets tickets, ICurrentUser currentUser)
    {
        _tickets = tickets;
        _currentUser = currentUser;
    }

    public Task<Result<KitchenTicketDto>> Handle(CompleteKitchenTicketCommand command, CancellationToken cancellationToken) =>
        _tickets.ChangeIdempotentAsync(
            command.Id,
            AuditActions.KitchenTicketCompleted,
            status => status == KitchenOrderStatus.Completed,
            (t, user, now) => t.Complete(user, now, PickupPolicy.KindFor(_currentUser, t.Order!)),
            cancellationToken,
            guard: t => PickupPolicy.CanConfirm(_currentUser, t.Order!) ? null : AppErrors.Forbidden(PickupPolicy.DeniedMessage),
            audit: t => new { t.TicketNumber, t.Status, Order = t.Order!.OrderNumber, t.PickupKind });
}
