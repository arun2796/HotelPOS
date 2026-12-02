using System.Globalization;
using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

public sealed record MergeOrdersCommand(MergeOrdersRequest Input)
    : ICommand<OrderDetailDto>, IHasInput<MergeOrdersRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class MergeOrdersRequestValidator : AbstractValidator<MergeOrdersRequest>
{
    public MergeOrdersRequestValidator()
    {
        RuleFor(x => x.TargetOrderId).GreaterThan(0);
        RuleFor(x => x.SourceOrderId).GreaterThan(0).NotEqual(x => x.TargetOrderId);
    }
}

internal sealed class MergeOrdersHandler : ICommandHandler<MergeOrdersCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly TableEvents _tableEvents;
    private readonly KitchenSync _kitchen;

    public MergeOrdersHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        TableEvents tableEvents,
        KitchenSync kitchen)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _events = events;
        _tableEvents = tableEvents;
        _kitchen = kitchen;
    }

    public async Task<Result<OrderDetailDto>> Handle(MergeOrdersCommand command, CancellationToken cancellationToken)
    {
        var req = command.Input;
        var target = await _db.Orders
            .Include(o => o.Table)
            .Include(o => o.Items).ThenInclude(i => i.Modifiers)
            .Include(o => o.OrderChairs).ThenInclude(oc => oc.Chair)
            .FirstOrDefaultAsync(o => o.Id == req.TargetOrderId, cancellationToken);
        if (target is null)
        {
            return AppErrors.NotFound("Order", req.TargetOrderId);
        }

        var source = await _db.Orders
            .Include(o => o.Table)
            .Include(o => o.Items).ThenInclude(i => i.Modifiers)
            .Include(o => o.OrderChairs).ThenInclude(oc => oc.Chair)
            .FirstOrDefaultAsync(o => o.Id == req.SourceOrderId, cancellationToken);
        if (source is null)
        {
            return AppErrors.NotFound("Order", req.SourceOrderId);
        }

        // A draft has not been sent to the kitchen and has not taken stock: moving its lines into a sent order would
        // later send them (and take stock) a second time, or bill them without a ticket (ORD-004, STK-003).
        if (target.Status == OrderStatus.Draft || source.Status == OrderStatus.Draft)
        {
            var draft = target.Status == OrderStatus.Draft ? target : source;
            return AppErrors.OrderLocked($"Order {draft.OrderNumber} is still a draft. Send it or discard it before merging.");
        }

        if (OrderStateMachine.IsTerminal(target.Status) || target.Status is OrderStatus.Paid or OrderStatus.BillRequested or OrderStatus.Billed)
        {
            return AppErrors.OrderLocked($"Order {target.OrderNumber} is {target.Status} and cannot absorb another order.");
        }

        if (OrderStateMachine.IsTerminal(source.Status) || source.Status is OrderStatus.Paid or OrderStatus.BillRequested or OrderStatus.Billed)
        {
            return AppErrors.OrderLocked($"Order {source.OrderNumber} is {source.Status} and cannot be merged.");
        }

        // Lines and tickets move together, each source batch after the target's own batches. Nothing is sent to the
        // kitchen again and no stock is taken: the dishes were committed when they were first sent (KIT-001, ORD-005).
        var batchOffset = target.CurrentBatch;
        var movedItems = source.ActiveItems.ToList();
        foreach (var item in movedItems)
        {
            source.ReleaseItem(item);
            target.AbsorbItemKeepingBatch(item, batchOffset);
        }

        var movedChairs = source.OrderChairs.Where(oc => oc.IsActive).ToList();
        foreach (var oc in movedChairs)
        {
            source.ReleaseOrderChair(oc);
            oc.ReassignOrder(target);
            target.AttachOrderChair(oc);
        }

        target.UpdateDetails(target.GuestCount + source.GuestCount, target.Notes);

        var targetTickets = await _kitchen.LoadTicketsAsync(target.Id, cancellationToken);
        var movedTickets = (await _kitchen.LoadTicketsAsync(source.Id, cancellationToken))
            .Where(k => k.Status != KitchenOrderStatus.Cancelled)
            .ToList();
        foreach (var ticket in movedTickets)
        {
            ticket.ReassignOrder(target, batchOffset);
        }

        var kitchenChange = _kitchen.Recompute(target, targetTickets.Concat(movedTickets).ToList(), target.Table);

        source.Cancel(_orders.UserId, $"Merged into Order #{target.OrderNumber}", _clock.UtcNow);

        if (source.Table is { } sourceTable && sourceTable.CurrentOrderId == source.Id)
        {
            var nextOpenOnSourceTable = await _db.Orders
                .Where(o => o.TableId == sourceTable.Id
                    && o.Id != source.Id
                    && o.Status != OrderStatus.Completed
                    && o.Status != OrderStatus.Cancelled)
                .OrderBy(o => o.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (nextOpenOnSourceTable is not null)
            {
                sourceTable.DetachOrder(keepGuestsSeated: true);
                var nextGuests = await _db.Orders.AsNoTracking()
                    .Where(o => o.TableId == sourceTable.Id && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled)
                    .SumAsync(o => o.GuestCount, cancellationToken);
                sourceTable.AttachChairOrder(nextOpenOnSourceTable, nextGuests, _clock.UtcNow);
            }
            else if (sourceTable.Id != target.TableId)
            {
                sourceTable.DetachOrder(keepGuestsSeated: false);
            }
        }

        var targetOpenBills = await _db.Bills
            .Where(b => b.OrderId == target.Id && b.Status == BillStatus.Open)
            .ToListAsync(cancellationToken);
        if (targetOpenBills.Count > 0)
        {
            var mergedChairNumbers = target.OrderChairs.Where(oc => oc.IsActive && oc.Chair is not null)
                .Select(oc => oc.Chair!.Number).OrderBy(n => n).ToList();
            foreach (var openBill in targetOpenBills)
            {
                openBill.StampSeatingLabel(target.OrderType, target.Table?.Code, target.BillLetter, mergedChairNumbers);
            }
        }

        _audit.Add(AuditActions.OrderMerged, nameof(Order), target.Id.ToString(CultureInfo.InvariantCulture),
            newValues: new { TargetOrderNumber = target.OrderNumber, MergedFromOrderNumber = source.OrderNumber, MovedItems = movedItems.Count });

        await _db.SaveChangesAsync(cancellationToken);

        _afterCommit.Enqueue(async () =>
        {
            await _events.PublishUpdatedAsync(target, "Merged");
            await _kitchen.PublishAsync(target, target.Table, kitchenChange, Array.Empty<KitchenOrder>(), movedTickets, Array.Empty<string>());
            if (target.Table is not null)
            {
                var updatedChairs = movedChairs.Where(oc => oc.Chair is not null).Select(oc => oc.Chair!).ToList();
                if (updatedChairs.Count > 0)
                {
                    var waiter = await _orders.WaiterNameAsync(target.WaiterId, CancellationToken.None);
                    await _tableEvents.PublishChairChangesAsync(updatedChairs, target.Table.Code, target.Id, target.OrderNumber, waiter);
                }
            }
            if (source.Table is not null)
            {
                await _tableEvents.PublishStatusAsync(source.Table);
            }
        });

        return (await _orders.GetAsync(target.Id, cancellationToken)).Value!;
    }
}
