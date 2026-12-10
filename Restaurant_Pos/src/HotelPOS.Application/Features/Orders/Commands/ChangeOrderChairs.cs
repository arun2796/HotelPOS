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

// Adds and releases chairs of one group in a single step (FLR-003, FLR-011): the party changes seats, or one guest leaves early
// while the others stay. It is the only way to change chairs on the same table; moving a group is for another table.
public sealed record ChangeOrderChairsCommand(
    int OrderId,
    IReadOnlyList<int> AddChairIds,
    IReadOnlyList<int> RemoveChairIds,
    ChairReleaseReason Reason,
    string RowVersion,
    int? GuestCount = null)
    : ICommand<OrderDetailDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class ChangeOrderChairsCommandValidator : AbstractValidator<ChangeOrderChairsCommand>
{
    public ChangeOrderChairsCommandValidator()
    {
        RuleFor(x => x.RowVersion).NotEmpty().WithMessage("RowVersion is required.");
        RuleFor(x => x.Reason).Must(r => r is ChairReleaseReason.Moved or ChairReleaseReason.Left)
            .WithMessage("The reason is Moved (the party changed seats) or Left (a guest left early).");
        RuleFor(x => x).Must(x => x.AddChairIds.Count > 0 || x.RemoveChairIds.Count > 0)
            .WithMessage("Choose the chairs to add or to release.");
        RuleFor(x => x.GuestCount).InclusiveBetween(FloorLimits.MinGuests, FloorLimits.MaxGuests).When(x => x.GuestCount is not null);
    }
}

internal sealed class ChangeOrderChairsHandler : ICommandHandler<ChangeOrderChairsCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly OrderSteps _orders;
    private readonly ChairLifecycle _chairs;
    private readonly TableMerges _merges;
    private readonly TableEvents _tableEvents;

    public ChangeOrderChairsHandler(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, OrderSteps orders, ChairLifecycle chairs, TableMerges merges, TableEvents tableEvents)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _orders = orders;
        _chairs = chairs;
        _merges = merges;
        _tableEvents = tableEvents;
    }

    public async Task<Result<OrderDetailDto>> Handle(ChangeOrderChairsCommand command, CancellationToken cancellationToken)
    {
        // One chair change per table at a time: read the order, its table and the chairs only after anybody seating there has committed.
        var lockTableId = await _db.Orders.AsNoTracking().Where(o => o.Id == command.OrderId).Select(o => o.TableId).FirstOrDefaultAsync(cancellationToken);
        if (lockTableId is { } toLock)
        {
            await _db.LockTableAsync(toLock, cancellationToken);
        }

        var (order, error) = await _orders.LoadForChangeAsync(command.OrderId, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        if (!RowVersions.Matches(order!.RowVersion, command.RowVersion))
        {
            return await _orders.ConflictAsync(order.Id, cancellationToken);
        }

        var locked = await _orders.EditLockErrorAsync(order, cancellationToken);
        if (locked is not null)
        {
            return locked;
        }

        if (!OrderStateMachine.IsActive(order.Status) || order.TableId is null)
        {
            return AppErrors.InvalidState("Only an active dine-in order can change its chairs.");
        }

        // Client UAT 2026-12-09 (merged tables): guests join a bill only while it is still open for food. Once the bill is asked for (or printed) its
        // guest count and chairs are on it; withdraw the bill request first, as for added dishes (ORD-010). Seats may still be swapped.
        var adding = command.AddChairIds.Except(command.RemoveChairIds).Any();
        if (adding && order.Status is OrderStatus.BillRequested or OrderStatus.Billed)
        {
            return AppErrors.InvalidState($"Order #{order.OrderNumber} is at the bill. Withdraw the bill request before adding guests.");
        }

        var table = await _db.Tables.Include(t => t.Chairs).FirstOrDefaultAsync(t => t.Id == order.TableId, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", order.TableId);
        }

        var waiterName = await _orders.WaiterNameAsync(order.WaiterId, cancellationToken);
        var guestsBefore = order.GuestCount;
        var change = await _chairs.ChangeChairsAsync(order, table, command.AddChairIds, command.RemoveChairIds, command.Reason, waiterName, _merges, cancellationToken);
        if (change.IsFailure)
        {
            return change.Error!;
        }

        // The party size follows the chairs in the same transaction: the guests asked for, else at least one per chair held.
        var held = order.OrderChairs.Count(oc => oc.IsActive);
        if (command.GuestCount is { } wanted && wanted < held)
        {
            return AppErrors.Validation("guestCount", $"The group holds {held} chairs, so it has at least {held} guests.");
        }

        var guests = command.GuestCount ?? Math.Max(order.GuestCount, held);
        if (guests != order.GuestCount)
        {
            order.UpdateDetails(guests, order.Notes);
        }

        if (change.Value.Taken.Count == 0 && change.Value.Released.Count == 0 && guests == guestsBefore)
        {
            return await _orders.GetAsync(order.Id, cancellationToken);
        }

        // The order row is part of the change (its version moves on, so another terminal holding the old one is told).
        _db.Entry(order).State = EntityState.Modified;
        _audit.Add(AuditActions.OrderChairsChanged, nameof(Order), order.Id.ToString(), newValues: new
        {
            order.OrderNumber,
            Table = table.Code,
            Added = change.Value.Taken.Select(c => c.Number).OrderBy(n => n).ToList(),
            Released = change.Value.Released.Select(c => c.Number).OrderBy(n => n).ToList(),
            AddedChairIds = change.Value.Taken.Select(c => c.Id).OrderBy(n => n).ToList(),
            GuestsBefore = guestsBefore,
            GuestsAfter = guests,
            command.Reason,
        });
        _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table, order.OrderNumber));

        // Every joined table a chair was taken on or given back on shows the change too (its status and occupancy count).
        var otherTableIds = change.Value.Taken.Concat(change.Value.Released).Select(c => c.TableId).Where(id => id != table.Id).Distinct().ToList();
        if (otherTableIds.Count > 0)
        {
            var others = await _db.Tables.Include(t => t.Chairs).Where(t => otherTableIds.Contains(t.Id)).ToListAsync(cancellationToken);
            foreach (var other in others)
            {
                _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(other, order.OrderNumber));
            }
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await _orders.ConflictAsync(order.Id, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_OrderChairs_ChairId_Active", StringComparison.OrdinalIgnoreCase) == true)
        {
            _db.ChangeTracker.Clear();
            return await _chairs.ConflictAfterRaceAsync(table.Id, command.AddChairIds, Array.Empty<int>(), cancellationToken);
        }

        return await _orders.GetAsync(order.Id, cancellationToken);
    }
}
