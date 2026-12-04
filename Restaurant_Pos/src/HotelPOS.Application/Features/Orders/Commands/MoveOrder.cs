using System.Globalization;
using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

public sealed record MoveOrderCommand(int OrderId, MoveOrderRequest Input)
    : ICommand<OrderDetailDto>, IHasInput<MoveOrderRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class MoveOrderRequestValidator : AbstractValidator<MoveOrderRequest>
{
    public MoveOrderRequestValidator()
    {
        RuleFor(x => x.TargetTableId).GreaterThan(0);
        RuleFor(x => x.RowVersion).NotEmpty().WithMessage("RowVersion is required.");
    }
}

internal sealed class MoveOrderHandler : ICommandHandler<MoveOrderCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly TableOccupancyService _occupancy;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly ChairLifecycle _chairs;
    private readonly TableEvents _tableEvents;
    private readonly TableMerges _merges;

    public MoveOrderHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        ChairLifecycle chairs,
        TableEvents tableEvents,
        TableOccupancyService occupancy,
        TableMerges merges)
    {
        _merges = merges;
        _occupancy = occupancy;
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _events = events;
        _chairs = chairs;
        _tableEvents = tableEvents;
    }

    public async Task<Result<OrderDetailDto>> Handle(MoveOrderCommand command, CancellationToken cancellationToken)
    {
        var req = command.Input;

        // Both tables are locked, lower id first, before anything is read: a move never races a seating or another move.
        var sourceTableId = await _db.Orders.AsNoTracking().Where(o => o.Id == command.OrderId).Select(o => o.TableId).FirstOrDefaultAsync(cancellationToken);
        foreach (var tableId in new[] { sourceTableId ?? 0, req.TargetTableId }.Where(id => id > 0).Distinct().OrderBy(id => id))
        {
            await _db.LockTableAsync(tableId, cancellationToken);
        }

        // Ownership like every other order change: another waiter's group is moved by a manager only (FLR-008).
        var (order, error) = await _orders.LoadForChangeAsync(command.OrderId, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        if (!RowVersions.Matches(order!.RowVersion, req.RowVersion))
        {
            return await _orders.ConflictAsync(order.Id, cancellationToken);
        }

        var locked = await _orders.EditLockErrorAsync(order, cancellationToken);
        if (locked is not null)
        {
            return locked;
        }

        if (OrderStateMachine.IsTerminal(order.Status) || order.Status == OrderStatus.Paid)
        {
            return AppErrors.OrderLocked($"Order {order.OrderNumber} is {order.Status} and cannot be moved.");
        }

        if (order.TableId == req.TargetTableId)
        {
            return AppErrors.InvalidState($"Order {order.OrderNumber} is already on this table. To change its chairs use change chairs.");
        }

        var targetTable = await _db.Tables
            .Include(t => t.Section)
            .Include(t => t.Chairs)
            .FirstOrDefaultAsync(t => t.Id == req.TargetTableId, cancellationToken);
        if (targetTable is null || !targetTable.IsActive)
        {
            return AppErrors.NotFound("Table", req.TargetTableId);
        }

        if (targetTable.IsMerged || targetTable.Status == TableStatus.OutOfService)
        {
            return AppErrors.TableNotAvailable(targetTable.Code);
        }

        // MT5, FLR-016: a party on joined tables is not carried to another table in one go. The guests on the joined tables get up (or move
        // to chairs of the main table) first; then the rest can move, and the group ends with the table it leaves.
        if (order.OrderChairs.Any(oc => oc.IsActive && oc.Chair is { } chair && chair.TableId != order.TableId))
        {
            return AppErrors.InvalidState($"Order {order.OrderNumber} sits on joined tables. Release the chairs on the joined tables first, then move the rest of the party.");
        }

        if (await _db.TableGroupMembers.AnyAsync(m => m.TableId == req.TargetTableId && m.LeftAtUtc == null, cancellationToken))
        {
            return AppErrors.TableNotAvailable(targetTable.Code);
        }

        var now = _clock.UtcNow;
        var oldTable = order.Table;
        var releasedChairs = new List<HotelPOS.Domain.Floor.Chair>();
        foreach (var oldLink in order.OrderChairs.Where(oc => oc.IsActive).ToList())
        {
            oldLink.Release(now, ChairReleaseReason.Moved);
            if (oldLink.Chair is not null)
            {
                oldLink.Chair.Release();
                releasedChairs.Add(oldLink.Chair);
            }
        }

        // The group keeps real chairs on the new table: the ones asked for, or the lowest free ones, one per guest.
        var targetChairIds = req.TargetChairIds;
        if (targetChairIds.Count == 0 && req.TargetChairNumbers.Count == 0)
        {
            var allocation = _chairs.AllocateFreeChairs(targetTable, order.GuestCount);
            if (allocation.IsFailure)
            {
                return allocation.Error!;
            }

            targetChairIds = allocation.Value;
        }

        var waiterName = await _orders.WaiterNameAsync(order.WaiterId, cancellationToken);
        var occupyResult = await _chairs.ResolveAndOccupyAsync(order, targetTable, targetChairIds, req.TargetChairNumbers, waiterName, cancellationToken);
        if (occupyResult.IsFailure)
        {
            return occupyResult.Error!;
        }

        order.MoveToTable(targetTable);
        targetTable.EnsureCanTakeChairOrder();
        await _chairs.RefreshDraftHoldAsync(order, startHold: false, cancellationToken);

        if (oldTable is not null && oldTable.Id != targetTable.Id)
        {
            var usedLetters = await _db.Orders.AsNoTracking()
                .Where(o => o.TableId == targetTable.Id
                    && o.Id != order.Id
                    && o.BillLetter != null
                    && o.Status != OrderStatus.Paid
                    && o.Status != OrderStatus.Completed
                    && o.Status != OrderStatus.Cancelled)
                .Select(o => o.BillLetter)
                .ToListAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(order.BillLetter) || usedLetters.Contains(order.BillLetter, StringComparer.OrdinalIgnoreCase))
            {
                order.SetBillLetter(BillLetterHelper.FirstAvailableLetter(targetTable.Capacity, usedLetters));
            }

        }

        // Both tables are derived again from the groups they have left or gained (FLR-013).
        await _occupancy.RecomputeAsync(targetTable, cancellationToken);
        if (oldTable is not null && oldTable.Id != targetTable.Id)
        {
            // The old table may now be free: its merged companions go back to independent tables with it (FLR-016).
            await _chairs.RecomputeAndFreeCompanionsAsync(oldTable, keepSeated: false, _merges, cancellationToken);
        }

        var openBills = await _db.Bills
            .Where(b => b.OrderId == order.Id && b.Status == BillStatus.Open)
            .ToListAsync(cancellationToken);
        if (openBills.Count > 0)
        {
            var currentChairNumbers = order.OrderChairs.Where(oc => oc.IsActive && oc.Chair is not null)
                .Select(oc => oc.Chair!.Number).OrderBy(n => n).ToList();
            foreach (var openBill in openBills)
            {
                openBill.StampSeatingLabel(order.OrderType, targetTable.Code, order.BillLetter, currentChairNumbers, updateTableCode: true);
            }
        }

        _audit.Add(AuditActions.OrderMoved, nameof(Order), order.Id.ToString(CultureInfo.InvariantCulture),
            newValues: new { order.OrderNumber, FromTable = oldTable?.Code, ToTable = targetTable.Code, Chairs = req.TargetChairNumbers });

        await _db.SaveChangesAsync(cancellationToken);

        _afterCommit.Enqueue(async () =>
        {
            await _events.PublishUpdatedAsync(order, "Moved");
            if (oldTable is not null)
            {
                if (releasedChairs.Count > 0)
                {
                    await _tableEvents.PublishChairChangesAsync(releasedChairs, oldTable.Code);
                }

                await _tableEvents.PublishStatusAsync(oldTable);
            }

            await _tableEvents.PublishStatusAsync(targetTable, order.OrderNumber);
        });

        return (await _orders.GetAsync(order.Id, cancellationToken)).Value!;
    }
}
