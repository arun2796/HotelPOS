using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Queries;

// Readable by every signed-in role (the endpoint has no permission policy).
public sealed record ListActiveOrdersQuery : IQuery<IReadOnlyList<OrderSummaryDto>>;

internal sealed class ListActiveOrdersHandler : IQueryHandler<ListActiveOrdersQuery, IReadOnlyList<OrderSummaryDto>>
{
    private readonly IAppDbContext _db;
    private readonly OrderSteps _orders;

    public ListActiveOrdersHandler(IAppDbContext db, OrderSteps orders)
    {
        _db = db;
        _orders = orders;
    }

    public async Task<Result<IReadOnlyList<OrderSummaryDto>>> Handle(ListActiveOrdersQuery request, CancellationToken cancellationToken) =>
        // Client UAT 2026-12-09 (P0): a paid takeaway or delivery whose food is still cooking or waiting at the pass stays here; it used
        // to vanish on payment because Paid was excluded outright.
        await _orders.SummariesAsync(OperationalOrders.Active(_db.Orders.AsNoTracking(), _db.KitchenOrders.AsNoTracking())
                .OrderBy(o => o.SubmittedAt ?? o.CreatedAt),
            cancellationToken);
}
