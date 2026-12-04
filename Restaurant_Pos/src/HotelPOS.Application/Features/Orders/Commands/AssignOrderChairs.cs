using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

public sealed record AssignOrderChairsCommand(int OrderId, AssignOrderChairsRequest Input)
    : ICommand<OrderDetailDto>, IHasInput<AssignOrderChairsRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class AssignOrderChairsRequestValidator : AbstractValidator<AssignOrderChairsRequest>
{
    public AssignOrderChairsRequestValidator()
    {
        RuleFor(x => x).Must(x => x.ChairIds.Count > 0 || x.ChairNumbers.Count > 0 || x.ChairRefs.Count > 0)
            .WithMessage("Select at least one chair.");
    }
}

internal sealed class AssignOrderChairsHandler : ICommandHandler<AssignOrderChairsCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly OrderSteps _orders;
    private readonly ChairLifecycle _chairs;
    private readonly TableEvents _tableEvents;

    public AssignOrderChairsHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        OrderSteps orders,
        ChairLifecycle chairs,
        TableEvents tableEvents)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _orders = orders;
        _chairs = chairs;
        _tableEvents = tableEvents;
    }

    public async Task<Result<OrderDetailDto>> Handle(AssignOrderChairsCommand command, CancellationToken cancellationToken)
    {
        // One chair change per table at a time: read the order, its table and the chairs only after any group being seated has committed.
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

        if (!OrderStateMachine.IsActive(order!.Status) || order.TableId is null)
        {
            return AppErrors.InvalidState("Only active dine-in orders can assign chairs.");
        }

        var tableId = order.TableId.Value;

        var table = await _db.Tables.Include(t => t.Chairs).FirstOrDefaultAsync(t => t.Id == tableId, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", tableId);
        }

        var waiterName = await _orders.WaiterNameAsync(order.WaiterId, cancellationToken);
        var occupy = await _chairs.ResolveAndOccupyAsync(order, table, command.Input.ChairIds, command.Input.ChairNumbers, waiterName, cancellationToken, chairRefs: command.Input.ChairRefs);
        if (occupy.IsFailure)
        {
            return occupy.Error!;
        }

        await _chairs.RefreshDraftHoldAsync(order, startHold: false, cancellationToken);
        if (command.Input.GuestCount is { } guests && guests > 0)
        {
            order.UpdateDetails(guests, order.Notes);
        }

        _audit.Add("Order.ChairsAssigned", nameof(Domain.Orders.Order), order.Id.ToString(),
            newValues: new { order.OrderNumber, Table = table.Code, Chairs = occupy.Value.Select(c => c.Number).ToList() });

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
            return await _chairs.ConflictAfterRaceAsync(tableId, command.Input.ChairIds.Concat(occupy.Value.Select(c => c.Id)).Distinct().ToList(), command.Input.ChairNumbers, cancellationToken);
        }

        _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table, order.OrderNumber));
        return await _orders.GetAsync(order.Id, cancellationToken);
    }
}
