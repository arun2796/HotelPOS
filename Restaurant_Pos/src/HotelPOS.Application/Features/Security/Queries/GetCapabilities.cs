using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Billing;
using HotelPOS.Application.Features.Orders;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Security.Queries;

// Phase 12 (SEC-008). Visibility is exactly that of GET api/orders/{id}: a waiter sees capabilities only of an order they may read.
public sealed record GetOrderCapabilitiesQuery(int Id) : IQuery<CapabilitiesDto>;

internal sealed class GetOrderCapabilitiesHandler : IQueryHandler<GetOrderCapabilitiesQuery, CapabilitiesDto>
{
    private readonly OrderSteps _orders;
    private readonly ICurrentUser _currentUser;

    public GetOrderCapabilitiesHandler(OrderSteps orders, ICurrentUser currentUser)
    {
        _orders = orders;
        _currentUser = currentUser;
    }

    public async Task<Result<CapabilitiesDto>> Handle(GetOrderCapabilitiesQuery request, CancellationToken cancellationToken)
    {
        var result = await _orders.GetAsync(request.Id, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error!;
        }

        var order = result.Value;
        if (order.OrderType == OrderType.DineIn
            && _orders.IsWaiterOnly
            && order.WaiterId != _orders.UserId
            && !await _orders.IsAnyWaiterEditAllowedAsync(cancellationToken))
        {
            return AppErrors.Forbidden("This order belongs to another waiter.");
        }

        return Capabilities.ForOrder(order, _currentUser, await _orders.IsLockedByOtherAsync(order.Id, cancellationToken));
    }
}

public sealed record GetBillCapabilitiesQuery(int Id) : IQuery<CapabilitiesDto>;

internal sealed class GetBillCapabilitiesHandler : IQueryHandler<GetBillCapabilitiesQuery, CapabilitiesDto>
{
    private readonly BillSteps _bills;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public GetBillCapabilitiesHandler(BillSteps bills, ICurrentUser currentUser, IClock clock)
    {
        _bills = bills;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<Result<CapabilitiesDto>> Handle(GetBillCapabilitiesQuery request, CancellationToken cancellationToken)
    {
        var result = await _bills.GetAsync(request.Id, cancellationToken);
        return result.IsFailure ? result.Error! : Capabilities.ForBill(result.Value, _currentUser, _clock.UtcNow);
    }
}
