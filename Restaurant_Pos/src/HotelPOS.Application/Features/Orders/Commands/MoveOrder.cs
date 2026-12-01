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
    }
}

internal sealed class MoveOrderHandler : ICommandHandler<MoveOrderCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly ChairLifecycle _chairs;
    private readonly TableEvents _tableEvents;

    public MoveOrderHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        ChairLifecycle chairs,
        TableEvents tableEvents)
    {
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
        var order = await _db.Orders
            .Include(o => o.Table).ThenInclude(t => t!.Chairs)
            .Include(o => o.OrderChairs).ThenInclude(oc => oc.Chair)
            .FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken);
        if (order is null)
        {
            return AppErrors.NotFound("Order", command.OrderId);
        }

        if (OrderStateMachine.IsTerminal(order.Status) || order.Status == OrderStatus.Paid)
        {
            return AppErrors.OrderLocked($"Order {order.OrderNumber} is {order.Status} and cannot be moved.");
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

        var now = _clock.UtcNow;
        var oldTable = order.Table;
        var releasedChairs = new List<HotelPOS.Domain.Floor.Chair>();
        foreach (var oldLink in order.OrderChairs.Where(oc => oc.IsActive).ToList())
        {
            oldLink.Release(now);
            if (oldLink.Chair is not null)
            {
                oldLink.Chair.Release();
                releasedChairs.Add(oldLink.Chair);
            }
        }

        var waiterName = await _orders.WaiterNameAsync(order.WaiterId, cancellationToken);
        var hasChairTargets = req.TargetChairIds.Count > 0 || req.TargetChairNumbers.Count > 0;
        if (hasChairTargets)
        {
            var occupyResult = await _chairs.ResolveAndOccupyAsync(order, targetTable, req.TargetChairIds, req.TargetChairNumbers, waiterName, cancellationToken);
            if (occupyResult.IsFailure)
            {
                return occupyResult.Error!;
            }

            order.MoveToTable(targetTable);
            var existingGuests = await _db.Orders.AsNoTracking()
                .Where(o => o.TableId == targetTable.Id && o.Id != order.Id && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled)
                .SumAsync(o => o.GuestCount, cancellationToken);
            targetTable.AttachChairOrder(order, existingGuests + order.GuestCount, now);
        }
        else
        {
            if (targetTable.Id != oldTable?.Id && !targetTable.CanTakeNewOrder)
            {
                return AppErrors.TableNotAvailable(targetTable.Code);
            }

            order.MoveToTable(targetTable);
            if (targetTable.Id != oldTable?.Id)
            {
                targetTable.AttachOrder(order, now);
            }
        }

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

            var otherOpen = await _db.Orders
                .Where(o => o.TableId == oldTable.Id && o.Id != order.Id && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled)
                .OrderBy(o => o.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (otherOpen is not null)
            {
                oldTable.DetachOrder(keepGuestsSeated: true);
                var remGuests = await _db.Orders.AsNoTracking()
                    .Where(o => o.TableId == oldTable.Id && o.Id != order.Id && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled)
                    .SumAsync(o => o.GuestCount, cancellationToken);
                oldTable.AttachChairOrder(otherOpen, remGuests, now);
            }
            else
            {
                oldTable.DetachOrder(keepGuestsSeated: false);
            }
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
