using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Kitchen.Commands;

// KIT-004 / BD-05: takeaway or delivery food is handed to the customer (or rider) at the counter by a cashier or manager
// holding kitchen.handover. Only for orders that are not dine-in, only while the ticket is Ready, and only while
// Kitchen.AllowCounterHandover is on. Audited as KitchenTicket.HandedOver with who collected it.
public sealed record HandoverKitchenTicketCommand(int Id, HandoverRequest Input)
    : ICommand<KitchenTicketDto>, IHasInput<HandoverRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.KitchenHandover;
}

public sealed class HandoverRequestValidator : AbstractValidator<HandoverRequest>
{
    public HandoverRequestValidator()
    {
        RuleFor(x => x.CollectedBy).MaximumLength(120);
    }
}

internal sealed class HandoverKitchenTicketHandler : ICommandHandler<HandoverKitchenTicketCommand, KitchenTicketDto>
{
    private readonly KitchenTickets _tickets;
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IRealtimeNotifier _realtime;

    public HandoverKitchenTicketHandler(KitchenTickets tickets, IAppDbContext db, IClock clock, IRealtimeNotifier realtime)
    {
        _tickets = tickets;
        _db = db;
        _clock = clock;
        _realtime = realtime;
    }

    public async Task<Result<KitchenTicketDto>> Handle(HandoverKitchenTicketCommand command, CancellationToken cancellationToken)
    {
        if (!await _db.BoolSettingAsync(SettingKeys.KitchenAllowCounterHandover, true, cancellationToken))
        {
            return AppErrors.BusinessRule("Counter handover is switched off. A waiter or manager confirms pickup instead.");
        }

        var collectedBy = command.Input.CollectedBy;
        return await _tickets.ChangeIdempotentAsync(
            command.Id,
            AuditActions.KitchenTicketHandedOver,
            status => status == KitchenOrderStatus.Completed,
            (t, user, now) => t.HandOver(user, now, collectedBy),
            cancellationToken,
            guard: t => t.Order!.OrderType == OrderType.DineIn
                ? AppErrors.BusinessRule($"Order {t.Order.OrderNumber} is a dine-in order: the waiter carries it to the table and confirms pickup.")
                : null,
            audit: t => new { t.TicketNumber, t.Status, Order = t.Order!.OrderNumber, t.PickupKind, CollectedBy = collectedBy },
            afterCommit: t => _realtime.PublishAsync(HubEvents.KitchenTicketHandedOver, new KitchenTicketHandedOverEvent
            {
                OccurredAtUtc = _clock.UtcNow,
                EntityId = t.Id,
                EntityVersion = RowVersions.Encode(t.RowVersion),
                TicketId = t.Id,
                TicketNumber = t.TicketNumber,
                OrderId = t.OrderId,
                StationId = t.PreparationStationId,
                CollectedBy = collectedBy,
            }, KitchenAudiences.Monitoring(t.PreparationStationId, t.Order!.WaiterId), CancellationToken.None));
    }
}
