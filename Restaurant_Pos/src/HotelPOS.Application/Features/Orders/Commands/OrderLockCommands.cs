using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

public sealed record AcquireOrderLockCommand(int OrderId) : ICommand<OrderDetailDto>, IRequirePermission
{
    public string Permission => Permissions.OrdersCreate;
}

internal sealed class AcquireOrderLockHandler : ICommandHandler<AcquireOrderLockCommand, OrderDetailDto>
{
    private static readonly TimeSpan LockTtl = TimeSpan.FromMinutes(5);
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAfterCommit _afterCommit;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;

    public AcquireOrderLockHandler(IAppDbContext db, IClock clock, IAfterCommit afterCommit, OrderSteps orders, OrderEvents events)
    {
        _db = db;
        _clock = clock;
        _afterCommit = afterCommit;
        _orders = orders;
        _events = events;
    }

    public async Task<Result<OrderDetailDto>> Handle(AcquireOrderLockCommand command, CancellationToken cancellationToken)
    {
        var order = await _db.Orders.FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken);
        if (order is null)
        {
            return AppErrors.NotFound("Order", command.OrderId);
        }

        var now = _clock.UtcNow;
        if (order.LockedByUserId is { } lockerId
            && lockerId != _orders.UserId
            && order.LockedAtUtc is { } lockedAt
            && lockedAt > now - LockTtl)
        {
            var detail = await _orders.GetDetailAsync(order.Id, cancellationToken);
            return new AppError(
                Contracts.Common.ErrorCodes.ConcurrencyConflict,
                $"Order #{order.OrderNumber} is in use by {order.LockedByWaiterName ?? "another waiter"}.");
        }

        var waiterName = await _orders.WaiterNameAsync(_orders.UserId, cancellationToken) ?? "Staff";
        order.AcquireEditLock(_orders.UserId, waiterName, now);
        await _db.SaveChangesAsync(cancellationToken);

        _afterCommit.Enqueue(() => _events.PublishUpdatedAsync(order, "Locked"));
        return (await _orders.GetAsync(order.Id, cancellationToken)).Value!;
    }
}

public sealed record ReleaseOrderLockCommand(int OrderId) : ICommand<OrderDetailDto>, IRequirePermission
{
    public string Permission => Permissions.OrdersCreate;
}

internal sealed class ReleaseOrderLockHandler : ICommandHandler<ReleaseOrderLockCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAfterCommit _afterCommit;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;

    public ReleaseOrderLockHandler(IAppDbContext db, IAfterCommit afterCommit, OrderSteps orders, OrderEvents events)
    {
        _db = db;
        _afterCommit = afterCommit;
        _orders = orders;
        _events = events;
    }

    public async Task<Result<OrderDetailDto>> Handle(ReleaseOrderLockCommand command, CancellationToken cancellationToken)
    {
        var order = await _db.Orders.FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken);
        if (order is null)
        {
            return AppErrors.NotFound("Order", command.OrderId);
        }

        if (order.LockedByUserId is { } lockerId && lockerId != _orders.UserId && !_orders.MayCancelAny)
        {
            return AppErrors.Forbidden($"Order #{order.OrderNumber} is in use by {order.LockedByWaiterName ?? "another waiter"}.");
        }

        order.ReleaseEditLock();
        await _db.SaveChangesAsync(cancellationToken);

        _afterCommit.Enqueue(() => _events.PublishUpdatedAsync(order, "Unlocked"));
        return (await _orders.GetAsync(order.Id, cancellationToken)).Value!;
    }
}
