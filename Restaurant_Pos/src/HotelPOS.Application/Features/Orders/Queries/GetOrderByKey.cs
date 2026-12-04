using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Queries;

// "Did my request succeed?" after a lost response: the order that was created, or that took a batch, with this
// Idempotency-Key. The same visibility rules as GetOrder apply (a waiter is not handed another waiter's order).
public sealed record GetOrderByKeyQuery(Guid Key) : IQuery<OrderDetailDto>;

internal sealed class GetOrderByKeyHandler : IQueryHandler<GetOrderByKeyQuery, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly OrderSteps _orders;

    public GetOrderByKeyHandler(IAppDbContext db, OrderSteps orders)
    {
        _db = db;
        _orders = orders;
    }

    public async Task<Result<OrderDetailDto>> Handle(GetOrderByKeyQuery request, CancellationToken cancellationToken)
    {
        var key = request.Key;
        var orderId = await _db.Orders.AsNoTracking().Where(o => o.IdempotencyKey == key).Select(o => (int?)o.Id).FirstOrDefaultAsync(cancellationToken)
            ?? await _db.OrderBatchKeys.AsNoTracking().Where(k => k.IdempotencyKey == key).Select(k => (int?)k.OrderId).FirstOrDefaultAsync(cancellationToken);
        if (orderId is null)
        {
            return AppErrors.NotFound("Order request", key);
        }

        return await new GetOrderHandler(_orders).Handle(new GetOrderQuery(orderId.Value), cancellationToken);
    }
}
