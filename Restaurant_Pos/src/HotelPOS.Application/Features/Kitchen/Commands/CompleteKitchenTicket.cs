using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Kitchen.Commands;

// Waiter pickup confirmation: kitchen staff and read-only Admin sessions cannot mark tickets picked on a waiter's behalf.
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

    public Task<Result<KitchenTicketDto>> Handle(CompleteKitchenTicketCommand command, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsInRole(Roles.Waiter) && !_currentUser.IsInRole(Roles.Manager))
        {
            return Task.FromResult<Result<KitchenTicketDto>>(
                AppErrors.Forbidden("Only an authorized waiter or manager can confirm ticket pickup."));
        }

        return _tickets.ChangeIdempotentAsync(
            command.Id,
            AuditActions.KitchenTicketCompleted,
            status => status == KitchenOrderStatus.Completed,
            (t, user, now) => t.Complete(user, now),
            cancellationToken);
    }
}
