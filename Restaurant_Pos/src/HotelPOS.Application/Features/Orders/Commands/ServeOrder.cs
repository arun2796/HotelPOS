using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

// The waiter takes ready tickets of the order to the table: the listed ones, or every ready ticket when the request names none.
// KIT-003 / SEC-005: same rule as the per-ticket pickup (PickupPolicy) - the owning waiter or a manager; never Admin, Cashier or
// Kitchen, even though they hold orders.create.
public sealed record ServeOrderCommand(int Id, ServeOrderRequest? Input = null) : ICommand<OrderDetailDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

internal sealed class ServeOrderHandler : ICommandHandler<ServeOrderCommand, OrderDetailDto>
{
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly KitchenSync _kitchen;
    private readonly ICurrentUser _currentUser;

    public ServeOrderHandler(IAuditTrail audit, IAfterCommit afterCommit, IClock clock, OrderSteps orders, KitchenSync kitchen, ICurrentUser currentUser)
    {
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _kitchen = kitchen;
        _currentUser = currentUser;
    }

    public async Task<Result<OrderDetailDto>> Handle(ServeOrderCommand command, CancellationToken cancellationToken)
    {
        var id = command.Id;
        // Same order lock as the bill and kitchen ticket commands (UAT 2026-12-09 scenario I), taken before the order is read.
        await _orders.LockAsync(id, cancellationToken);
        var order = await _orders.WithItems().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return AppErrors.NotFound("Order", id);
        }

        if (!PickupPolicy.CanConfirm(_currentUser, order))
        {
            return AppErrors.Forbidden(PickupPolicy.DeniedMessage);
        }

        var tickets = await _kitchen.LoadTicketsAsync(order.Id, cancellationToken);
        var wanted = command.Input?.TicketIds is { Count: > 0 } ids ? ids.ToHashSet() : null;
        if (wanted is not null && wanted.Any(t => tickets.All(k => k.Id != t)))
        {
            return AppErrors.BusinessRule($"Some of the tickets are not part of order {order.OrderNumber}.");
        }

        var ready = tickets.Where(t => t.Status == KitchenOrderStatus.Ready && (wanted is null || wanted.Contains(t.Id))).ToList();
        if (ready.Count == 0)
        {
            return AppErrors.InvalidState($"Nothing of order {order.OrderNumber} is ready to serve.", await _orders.GetDetailAsync(id, cancellationToken));
        }

        var now = _clock.UtcNow;
        var kind = PickupPolicy.KindFor(_currentUser, order);
        foreach (var ticket in ready)
        {
            ticket.Complete(_orders.UserId, now, kind);
        }

        var table = order.Table!;
        var change = await _kitchen.RecomputeAsync(order, tickets, table, cancellationToken, await _kitchen.AutoCloseEnabledAsync(cancellationToken));
        _audit.Add(AuditActions.OrderServed, nameof(Order), order.Id.ToString(),
            newValues: new { order.OrderNumber, Tickets = ready.Select(t => t.TicketNumber).ToList(), order.Status, PickupKind = kind });

        var result = await _orders.SaveAsync(order, cancellationToken);
        if (result.IsSuccess)
        {
            _afterCommit.Enqueue(() => _kitchen.PublishAsync(order, table, change, Array.Empty<KitchenOrder>(), ready, Array.Empty<string>()));
        }

        return result;
    }
}
