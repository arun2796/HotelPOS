using System.Globalization;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

// Putting active orders together is an explicit step (MT7): the caller names the target and the sources, sees the preview, and confirms with
// a reason. Each order must be one the caller may change (the waiter of all of them, or a manager). The items and kitchen tickets move to
// the target and keep their batch and KOT numbers; nothing is sent to the kitchen again and no stock is taken (the dishes were committed
// when they were first sent). Each source stays on record, cancelled, pointing at the target (OrderConsolidations).
// RequireRowVersions: the old merge route passes false (it never carried versions).
public sealed record ConsolidateOrdersCommand(
    int TargetOrderId,
    IReadOnlyList<int> SourceOrderIds,
    IReadOnlyDictionary<int, string> RowVersions,
    string Reason,
    bool RequireRowVersions = false,
    bool FromCounterCombine = false)
    : ICommand<OrderDetailDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

// The rules both the preview and the command apply, so they can never disagree.
internal static class ConsolidationRules
{
    public static AppError? StateError(Order target, IReadOnlyList<Order> sources)
    {
        // A draft has not been sent to the kitchen and has not taken stock: moving its lines into a sent order would later send them
        // (and take stock) a second time, or bill them without a ticket (ORD-004, STK-003).
        var draft = new[] { target }.Concat(sources).FirstOrDefault(o => o.Status == OrderStatus.Draft);
        if (draft is not null)
        {
            return AppErrors.OrderLocked($"Order {draft.OrderNumber} is still a draft. Send it or discard it before combining orders.");
        }

        if (OrderStateMachine.IsTerminal(target.Status) || target.Status is OrderStatus.Paid or OrderStatus.BillRequested or OrderStatus.Billed)
        {
            return AppErrors.OrderLocked($"Order {target.OrderNumber} is {target.Status} and cannot absorb another order.");
        }

        var blocked = sources.FirstOrDefault(s => OrderStateMachine.IsTerminal(s.Status) || s.Status is OrderStatus.Paid or OrderStatus.BillRequested or OrderStatus.Billed);
        return blocked is null ? null : AppErrors.OrderLocked($"Order {blocked.OrderNumber} is {blocked.Status} and cannot be combined.");
    }
}

internal sealed class ConsolidateOrdersHandler : ICommandHandler<ConsolidateOrdersCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly TableOccupancyService _occupancy;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly TableEvents _tableEvents;
    private readonly KitchenSync _kitchen;
    private readonly TableMerges _merges;

    public ConsolidateOrdersHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        TableEvents tableEvents,
        KitchenSync kitchen,
        TableOccupancyService occupancy,
        TableMerges merges)
    {
        _occupancy = occupancy;
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _events = events;
        _tableEvents = tableEvents;
        _kitchen = kitchen;
        _merges = merges;
    }

    public async Task<Result<OrderDetailDto>> Handle(ConsolidateOrdersCommand command, CancellationToken cancellationToken)
    {
        var sourceIds = command.SourceOrderIds.Distinct().ToList();
        if (sourceIds.Count == 0 || sourceIds.Contains(command.TargetOrderId))
        {
            return AppErrors.Validation("sourceOrderIds", "Choose at least one other order to combine into this one.");
        }

        var reason = command.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0 || reason.Length > OrderLimits.ReasonMaxLength)
        {
            return AppErrors.Validation("reason", $"Say why the orders are combined (up to {OrderLimits.ReasonMaxLength} characters).");
        }

        // Every order must be one the caller may change, and nothing is touched before all of them were checked.
        var (loadedTarget, targetError) = await _orders.LoadForChangeAsync(command.TargetOrderId, cancellationToken, command.FromCounterCombine);
        if (targetError is not null)
        {
            return targetError;
        }

        var sources = new List<Order>();
        foreach (var id in sourceIds)
        {
            var (loaded, error) = await _orders.LoadForChangeAsync(id, cancellationToken, command.FromCounterCombine);
            if (error is not null)
            {
                return error;
            }

            sources.Add(loaded!);
        }

        var target = loadedTarget!;
        foreach (var order in sources.Prepend(target))
        {
            if (command.RequireRowVersions && !command.RowVersions.ContainsKey(order.Id))
            {
                return AppErrors.Validation("rowVersions", $"The version of order {order.OrderNumber} is missing. Reload the orders and try again.");
            }

            if (command.RowVersions.TryGetValue(order.Id, out var version) && !RowVersions.Matches(order.RowVersion, version))
            {
                return await _orders.ConflictAsync(order.Id, cancellationToken);
            }

            var locked = await _orders.EditLockErrorAsync(order, cancellationToken);
            if (locked is not null)
            {
                return locked;
            }
        }

        var stateError = ConsolidationRules.StateError(target, sources);
        if (stateError is not null)
        {
            return stateError;
        }

        var involvedIds = sources.Select(s => s.Id).Append(target.Id).ToList();
        if (await _db.Bills.AnyAsync(b => involvedIds.Contains(b.OrderId) && b.Payments.Any(), cancellationToken))
        {
            return AppErrors.OrderLocked("An order that has a payment cannot be combined with another one.");
        }

        var now = _clock.UtcNow;
        var targetTickets = await _kitchen.LoadTicketsAsync(target.Id, cancellationToken);
        var allMovedTickets = new List<KitchenOrder>();
        var movedChairs = new List<OrderChair>();
        var freedTables = new List<HotelPOS.Domain.Floor.Table>();
        var movedItemCount = 0;
        foreach (var source in sources)
        {
            // Lines and tickets move together, each source batch after the target's own batches (KIT-001, ORD-005).
            var batchOffset = target.CurrentBatch;
            var movedItems = source.ActiveItems.ToList();
            foreach (var item in movedItems)
            {
                source.ReleaseItem(item);
                target.AbsorbItemKeepingBatch(item, batchOffset);
            }

            var chairs = source.OrderChairs.Where(oc => oc.IsActive).ToList();
            foreach (var oc in chairs)
            {
                source.ReleaseOrderChair(oc);
                oc.ReassignOrder(target);
                target.AttachOrderChair(oc);
            }

            movedChairs.AddRange(chairs);
            target.UpdateDetails(target.GuestCount + source.GuestCount, target.Notes);

            var tickets = (await _kitchen.LoadTicketsAsync(source.Id, cancellationToken))
                .Where(k => k.Status != KitchenOrderStatus.Cancelled)
                .ToList();
            foreach (var ticket in tickets)
            {
                ticket.ReassignOrder(target, batchOffset);
            }

            allMovedTickets.AddRange(tickets);
            movedItemCount += movedItems.Count;

            // The source is cancelled first so its table is derived from the groups that are left (FLR-013).
            source.CloseAsConsolidatedSource(_orders.UserId, $"Consolidated into Order #{target.OrderNumber}: {reason}", now);
            source.MarkConsolidatedInto(target.Id);
            _db.OrderConsolidations.Add(new OrderConsolidation(source.Id, target.Id, _orders.UserId, reason, movedItems.Count, tickets.Count, now));
            if (source.Table is { } sourceTable && sourceTable.Id != target.TableId)
            {
                freedTables.Add(sourceTable);
            }
        }

        var kitchenChange = await _kitchen.RecomputeAsync(target, targetTickets.Concat(allMovedTickets).ToList(), target.Table, cancellationToken);
        foreach (var sourceTable in freedTables.DistinctBy(t => t.Id))
        {
            await _occupancy.RecomputeAsync(sourceTable, cancellationToken);
            await _merges.ReleaseCompanionsAsync(sourceTable, cancellationToken);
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
            newValues: new
            {
                TargetOrderNumber = target.OrderNumber,
                ConsolidatedOrderNumbers = sources.Select(s => s.OrderNumber).ToList(),
                MovedItems = movedItemCount,
                Reason = reason,
            });

        var saved = await _orders.SaveAsync(target, cancellationToken);
        if (saved.IsFailure)
        {
            return saved;
        }

        _afterCommit.Enqueue(async () =>
        {
            await _events.PublishUpdatedAsync(target, "Merged");
            await _kitchen.PublishAsync(target, target.Table, kitchenChange, Array.Empty<KitchenOrder>(), allMovedTickets, Array.Empty<string>());
            if (target.Table is not null)
            {
                var updatedChairs = movedChairs.Where(oc => oc.Chair is not null).Select(oc => oc.Chair!).ToList();
                if (updatedChairs.Count > 0)
                {
                    var waiter = await _orders.WaiterNameAsync(target.WaiterId, CancellationToken.None);
                    await _tableEvents.PublishChairChangesAsync(updatedChairs, target.Table.Code, target.Id, target.OrderNumber, waiter);
                }
            }

            foreach (var sourceTable in freedTables.DistinctBy(t => t.Id))
            {
                await _tableEvents.PublishStatusAsync(sourceTable);
            }
        });

        return saved;
    }
}
