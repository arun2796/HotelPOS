using System.Globalization;
using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Queries;

// Readable by every signed-in role (the endpoint has no permission policy).
public sealed record ListOrdersQuery(OrderQuery Input) : IQuery<PagedResult<OrderSummaryDto>>, IHasInput<OrderQuery>;

public sealed class OrderQueryValidator : AbstractValidator<OrderQuery>
{
    public OrderQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, OrderQuery.MaxPageSize);
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.Scope).IsInEnum().When(x => x.Scope is not null);
    }
}

internal sealed class ListOrdersHandler : IQueryHandler<ListOrdersQuery, PagedResult<OrderSummaryDto>>
{
    private readonly IAppDbContext _db;
    private readonly OrderSteps _orders;
    private readonly ICurrentUser _currentUser;

    public ListOrdersHandler(IAppDbContext db, OrderSteps orders, ICurrentUser currentUser)
    {
        _db = db;
        _orders = orders;
        _currentUser = currentUser;
    }

    public async Task<Result<PagedResult<OrderSummaryDto>>> Handle(ListOrdersQuery request, CancellationToken cancellationToken)
    {
        var query = request.Input;
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, PagedQuery.MaxPageSize);
        var orders = _db.Orders.AsNoTracking();
        if (query.Status is { } status)
        {
            orders = orders.Where(o => o.Status == status);
        }

        if (query.OrderType is { } orderType)
        {
            orders = orders.Where(o => o.OrderType == orderType);
        }

        if (query.TableId is { } tableId)
        {
            orders = orders.Where(o => o.TableId == tableId);
        }

        if (query.WaiterId is { } waiterId)
        {
            orders = orders.Where(o => o.WaiterId == waiterId);
        }

        if (query.Mine == true && _currentUser.UserId is { } myId)
        {
            orders = orders.Where(o => o.WaiterId == myId);
        }

        if (query.FromUtc is { } from)
        {
            orders = orders.Where(o => o.CreatedAt >= from);
        }

        if (query.ToUtc is { } to)
        {
            orders = orders.Where(o => o.CreatedAt < to);
        }

        // Client UAT 2026-12-09: Active / History share one definition with GET api/orders/active (OperationalOrders).
        orders = query.Scope switch
        {
            OrderListScope.Active => OperationalOrders.Active(orders, _db.KitchenOrders.AsNoTracking()),
            OrderListScope.History => OperationalOrders.History(orders, _db.KitchenOrders.AsNoTracking()),
            _ => orders,
        };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var text = query.Search.Trim().TrimStart('#').ToLower();
            var number = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : (int?)null;
            orders = orders.Where(o => (number != null && o.OrderNumber == number)
                || (o.CustomerName != null && o.CustomerName.ToLower().Contains(text))
                || (o.CustomerPhone != null && o.CustomerPhone.Contains(text))
                || (o.Table != null && o.Table.Code.ToLower().Contains(text)));
        }

        var total = await orders.CountAsync(cancellationToken);
        // History reads newest-closed first; everything else newest-created first.
        var ordered = query.Scope == OrderListScope.History
            ? orders.OrderByDescending(o => o.ClosedAt ?? o.CancelledAt ?? o.CreatedAt).ThenByDescending(o => o.Id)
            : orders.OrderByDescending(o => o.CreatedAt);
        var items = await _orders.SummariesAsync(ordered.Skip((page - 1) * pageSize).Take(pageSize), cancellationToken);
        return new PagedResult<OrderSummaryDto> { Items = items, Page = page, PageSize = pageSize, TotalCount = total };
    }
}
