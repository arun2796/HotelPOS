using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Billing;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

public sealed record CancelOrderCommand(int Id, CancelOrderRequest Input)
    : ICommand<OrderDetailDto>, IHasInput<CancelOrderRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class CancelOrderRequestValidator : AbstractValidator<CancelOrderRequest>
{
    public CancelOrderRequestValidator()
    {
        RuleFor(x => x.Reason).MaximumLength(OrderLimits.ReasonMaxLength);
    }
}

internal sealed class CancelOrderHandler : ICommandHandler<CancelOrderCommand, OrderDetailDto>
{
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly KitchenSync _kitchen;
    private readonly TableEvents _tableEvents;
    private readonly TableMerges _merges;
    private readonly ChairLifecycle _chairs;
    private readonly OrderStock _stock;
    private readonly ManagerApprovals _approvals;

    public CancelOrderHandler(
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        KitchenSync kitchen,
        TableEvents tableEvents,
        TableMerges merges,
        ChairLifecycle chairs,
        OrderStock stock,
        ManagerApprovals approvals)
    {
        _merges = merges;
        _chairs = chairs;
        _stock = stock;
        _approvals = approvals;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _events = events;
        _kitchen = kitchen;
        _tableEvents = tableEvents;
    }

    public async Task<Result<OrderDetailDto>> Handle(CancelOrderCommand command, CancellationToken cancellationToken)
    {
        var (id, request) = (command.Id, command.Input);
        var order = await _orders.WithItems().Include(o => o.Table).FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return AppErrors.NotFound("Order", id);
        }

        // Another waiter is editing this order: wait for them, or a manager overrides (SEC-004).
        if (await _orders.EditLockErrorAsync(order, cancellationToken) is { } locked)
        {
            return locked;
        }

        int? approverId = null;
        var isOwner = await _orders.IsOwnerAsync(order, cancellationToken);
        switch (OrderStateMachine.CanCancel(order.Status, _orders.MayCancelAny, isOwner))
        {
            case CancelPermission.NotOwner:
                return AppErrors.Forbidden("Only the waiter who took this order or a manager can cancel it.");
            case CancelPermission.ManagerOnly:
                if (request.Approval is null)
                {
                    return AppErrors.Forbidden($"Order {order.OrderNumber} is already being prepared. Only a manager can cancel it.");
                }

                var approval = await _approvals.ApproveAsync(request.Approval, ApprovalActions.Void, $"Cancel preparing order #{order.OrderNumber}", cancellationToken);
                if (approval.IsFailure)
                {
                    return approval.Error!;
                }

                approverId = approval.Value;
                if (string.IsNullOrWhiteSpace(request.Reason))
                {
                    return AppErrors.Validation("reason", "Enter the reason for cancelling an order that is being prepared.");
                }

                break;
            case CancelPermission.NotCancellable:
                return AppErrors.InvalidState($"Order {order.OrderNumber} is {order.Status} and cannot be cancelled.", await _orders.GetDetailAsync(id, cancellationToken));
            case CancelPermission.AllowedWithReason when string.IsNullOrWhiteSpace(request.Reason):
                return AppErrors.Validation("reason", "Enter the reason for cancelling an order that is being prepared.");
        }

        var table = order.Table;
        var tableCode = OrderChannels.TableLabel(order.OrderType, order.OrderNumber, table?.Code);
        var allTickets = await _kitchen.LoadTicketsAsync(order.Id, cancellationToken);
        var openTickets = allTickets.Where(t => t.IsOpen).ToList();
        var started = allTickets.SelectMany(t => t.Items.Select(i => (i.OrderItemId, t.Status)))
            .ToDictionary(x => x.OrderItemId, x => x.Status != KitchenOrderStatus.New);
        foreach (var ticket in openTickets)
        {
            ticket.Cancel(_clock.UtcNow);
        }

        // STK-001: only dishes the kitchen had not started go back on the stock count; started ones are written off (BD-21).
        await _stock.DisposeCancelledAsync(
            order.Items.Where(i => i.Status == OrderItemStatus.Sent).Select(i => (i, started.GetValueOrDefault(i.Id))),
            request.Disposition, request.Reason, order.Id, cancellationToken);

        order.Cancel(_orders.UserId, request.Reason, _clock.UtcNow);
        await _chairs.ReleaseOrderChairsAsync(order, table, order.OpenedOnOccupiedTable, _merges, cancellationToken);

        _audit.Add(AuditActions.OrderCancelled, nameof(Order), order.Id.ToString(),
            newValues: new { order.OrderNumber, Table = tableCode, order.CancelReason, ApproverId = approverId });

        var result = await _orders.SaveAsync(order, cancellationToken);
        if (result.IsSuccess)
        {
            _afterCommit.Enqueue(() => _events.PublishCancelledAsync(order, tableCode));
            if (table != null)
            {
                _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table));
            }
            _afterCommit.Enqueue(() => _kitchen.PublishAsync(order, table, new KitchenChange(order.Status, order.Status, table?.Status ?? TableStatus.Available, table?.Status ?? TableStatus.Available),
                Array.Empty<KitchenOrder>(), openTickets, Array.Empty<string>()));
        }

        return result;
    }
}
