using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

/// <summary>Reassigns an active order (and any pending open/finalized bills for it) to another active waiter.</summary>
public sealed record TransferOrderCommand(int OrderId, TransferOrderRequest Input)
    : ICommand<OrderDetailDto>, IHasInput<TransferOrderRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class TransferOrderRequestValidator : AbstractValidator<TransferOrderRequest>
{
    public TransferOrderRequestValidator()
    {
        RuleFor(x => x.WaiterId).GreaterThan(0);
        RuleFor(x => x.RowVersion).NotEmpty();
    }
}

internal sealed class TransferOrderHandler : ICommandHandler<TransferOrderCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly TableEvents _tableEvents;

    public TransferOrderHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        OrderSteps orders,
        OrderEvents events,
        TableEvents tableEvents)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _orders = orders;
        _events = events;
        _tableEvents = tableEvents;
    }

    public async Task<Result<OrderDetailDto>> Handle(TransferOrderCommand command, CancellationToken cancellationToken)
    {
        var (id, request) = (command.OrderId, command.Input);
        var (order, error) = await _orders.LoadForChangeAsync(id, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        if (!RowVersions.Matches(order!.RowVersion, request.RowVersion))
        {
            return await _orders.ConflictAsync(id, cancellationToken);
        }

        if (OrderStateMachine.IsTerminal(order.Status) || order.Status == OrderStatus.Paid)
        {
            return AppErrors.OrderLocked($"Order {order.OrderNumber} is {order.Status} and can no longer be transferred.");
        }

        var targetUser = await _db.Users.AsNoTracking()
            .Where(u => u.Id == request.WaiterId && u.IsActive)
            .Select(u => new { u.Id, u.DisplayName })
            .FirstOrDefaultAsync(cancellationToken);
        if (targetUser is null)
        {
            return AppErrors.Validation("waiterId", "Selected staff member was not found or is inactive.");
        }

        var oldWaiterId = order.WaiterId;
        if (oldWaiterId == targetUser.Id)
        {
            return await _orders.GetAsync(order.Id, cancellationToken);
        }

        order.ReassignWaiter(targetUser.Id);

        var openBills = await _db.Bills
            .Where(b => b.OrderId == order.Id && b.Status != BillStatus.Settled && b.Status != BillStatus.Voided)
            .ToListAsync(cancellationToken);
        foreach (var bill in openBills)
        {
            bill.ReassignWaiter(targetUser.Id);
        }

        _audit.Add(AuditActions.OrderUpdated, nameof(Order), order.Id.ToString(),
            new { WaiterId = oldWaiterId },
            new { WaiterId = targetUser.Id, WaiterName = targetUser.DisplayName });

        var result = await _orders.SaveAsync(order, cancellationToken);
        if (result.IsSuccess)
        {
            _afterCommit.Enqueue(() => _events.PublishUpdatedAsync(order, OrderChangeTypes.WaiterChanged));
            if (order.Table is not null)
            {
                _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(order.Table, order.OrderNumber));
            }
        }

        return result;
    }
}
