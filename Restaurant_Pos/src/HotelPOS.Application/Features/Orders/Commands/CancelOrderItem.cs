using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Billing;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

// Cancels one line that is already with the kitchen.
public sealed record CancelOrderItemCommand(int Id, int ItemId, CancelOrderItemRequest Input)
    : ICommand<OrderDetailDto>, IHasInput<CancelOrderItemRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class CancelOrderItemRequestValidator : AbstractValidator<CancelOrderItemRequest>
{
    public CancelOrderItemRequestValidator()
    {
        RuleFor(x => x.Reason).MaximumLength(OrderLimits.ReasonMaxLength);
    }
}

internal sealed class CancelOrderItemHandler : ICommandHandler<CancelOrderItemCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly KitchenSync _kitchen;
    private readonly OrderStock _stock;
    private readonly ManagerApprovals _approvals;
    private readonly KitchenAmendmentSlips _slips;

    public CancelOrderItemHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        KitchenSync kitchen,
        OrderStock stock,
        ManagerApprovals approvals,
        KitchenAmendmentSlips slips)
    {
        _slips = slips;
        _stock = stock;
        _approvals = approvals;
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _events = events;
        _kitchen = kitchen;
    }

    public async Task<Result<OrderDetailDto>> Handle(CancelOrderItemCommand command, CancellationToken cancellationToken)
    {
        var (id, itemId, request) = (command.Id, command.ItemId, command.Input);
        var order = await _orders.WithItems().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        var item = order?.Items.FirstOrDefault(i => i.Id == itemId);
        if (order is null || item is null)
        {
            return AppErrors.NotFound("Order item", itemId);
        }

        // Another waiter is editing this order: wait for them, or a manager overrides (SEC-004).
        if (await _orders.EditLockErrorAsync(order, cancellationToken) is { } locked)
        {
            return locked;
        }

        if (!OrderStateMachine.IsInKitchenBand(order.Status))
        {
            return AppErrors.OrderLocked($"Order {order.OrderNumber} is {order.Status}; reopen the bill to change its items.", await _orders.GetDetailAsync(id, cancellationToken));
        }

        if (item.Status != OrderItemStatus.Sent)
        {
            return AppErrors.InvalidState($"{item.DisplayName} is not with the kitchen; change the draft instead.", await _orders.GetDetailAsync(id, cancellationToken));
        }

        var tickets = await _kitchen.LoadTicketsAsync(order.Id, cancellationToken);
        var ticket = tickets.First(t => t.Items.Any(i => i.OrderItemId == itemId));
        int? approverId = null;
        var isOwner = await _orders.IsOwnerAsync(order, cancellationToken);
        var mayCancelAny = _orders.MayCancelAny;
        switch (ticket.Status)
        {
            case KitchenOrderStatus.New or KitchenOrderStatus.Accepted when !mayCancelAny && !isOwner:
                return AppErrors.Forbidden("Only the waiter who took this order or a manager can cancel its items.");
            case KitchenOrderStatus.Preparing when !mayCancelAny:
                if (request.Approval is null)
                {
                    return AppErrors.Forbidden($"{item.DisplayName} is already being prepared. Only a manager can cancel it.");
                }

                var approval = await _approvals.ApproveAsync(request.Approval, ApprovalActions.Void, $"Cancel preparing item {item.DisplayName}", cancellationToken);
                if (approval.IsFailure)
                {
                    return approval.Error!;
                }

                approverId = approval.Value;
                if (string.IsNullOrWhiteSpace(request.Reason))
                {
                    return AppErrors.Validation("reason", "Enter the reason for cancelling a dish that is being prepared.");
                }

                break;
            // Same rule as cancelling a whole order: once the kitchen has started, the reason is required.
            case KitchenOrderStatus.Preparing when string.IsNullOrWhiteSpace(request.Reason):
                return AppErrors.Validation("reason", "Enter the reason for cancelling a dish that is being prepared.");
            case KitchenOrderStatus.Ready or KitchenOrderStatus.Completed or KitchenOrderStatus.Cancelled:
                return AppErrors.InvalidState($"{item.DisplayName} is already {ticket.Status} and cannot be cancelled.", await _orders.GetDetailAsync(id, cancellationToken));
        }

        var now = _clock.UtcNow;
        // STK-002: a dish whose ticket is Preparing is never put back on the count (BD-21): it is written off.
        await _stock.DisposeCancelledAsync(
            new[] { (item, ticket.Status != KitchenOrderStatus.New) },
            request.Disposition, request.Reason, order.Id, cancellationToken);
        item.CancelSent(_orders.UserId, request.Reason);
        ticket.CancelItem(itemId, now);

        // ORD-006 / PRN-005: the station gets a CANCEL slip; the printed ticket itself is not reprinted.
        var slip = await _slips.AddAsync(ticket, item, AmendKind.Cancel, item.Quantity, 0, item.Notes, null, request.Reason, false, approverId, _orders.UserId, cancellationToken);
        _db.Entry(order).State = EntityState.Modified;
        var table = order.Table!;
        var change = await _kitchen.RecomputeAsync(order, tickets, table, cancellationToken);
        _audit.Add(AuditActions.OrderItemCancelled, nameof(Order), order.Id.ToString(),
            newValues: new { order.OrderNumber, ItemName = item.DisplayName, item.Quantity, Ticket = ticket.TicketNumber, request.Reason, ApproverId = approverId });

        var result = await _orders.SaveAsync(order, cancellationToken);
        if (result.IsSuccess)
        {
            _afterCommit.Enqueue(() => _events.PublishUpdatedAsync(order, OrderChangeTypes.ItemCancelled));
            _afterCommit.Enqueue(() => _kitchen.PublishAsync(order, table, change, Array.Empty<KitchenOrder>(), new[] { ticket }, Array.Empty<string>()));
            _afterCommit.Enqueue(() => _slips.PublishAsync(slip, ticket, order, AmendKind.Cancel));
        }

        return result;
    }
}
