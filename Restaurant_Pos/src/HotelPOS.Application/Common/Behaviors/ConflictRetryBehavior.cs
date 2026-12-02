using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Common.Behaviors;

// Outside TransactionBehavior: when an additive command lost a race (409 CONCURRENCY_CONFLICT) its transaction has been rolled
// back, so it is run once more from the start in a new one (ORD-010). If it loses again, or it carries no idempotency key, the
// client is told how the order stands now (AppendConflictDto) so it can keep its cart and review and resend.
internal sealed class ConflictRetryBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
    where TResponse : Result, IFailureResult<TResponse>
{
    private readonly IAppDbContext _db;

    public ConflictRetryBehavior(IAppDbContext db)
    {
        _db = db;
    }

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var response = await next(cancellationToken);
        if (request is not IRetryOnConflict retry || !IsConflict(response))
        {
            return response;
        }

        if (retry.RetryOnConflict)
        {
            response = await next(cancellationToken);
            if (!IsConflict(response))
            {
                return response;
            }
        }

        var current = await _db.Orders.AsNoTracking()
            .Where(o => o.Id == retry.OrderId)
            .Select(o => new { o.RowVersion, Items = o.Items.Count(i => i.Status != OrderItemStatus.Cancelled) })
            .FirstOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return response;
        }

        return TResponse.Failure(response.Error! with
        {
            Data = new AppendConflictDto
            {
                OrderRowVersion = RowVersions.Encode(current.RowVersion),
                Reason = AppendConflictReasons.Changed,
                CurrentItemsCount = current.Items,
            },
        });
    }

    private static bool IsConflict(TResponse response) =>
        response.IsFailure && response.Error!.Code == ErrorCodes.ConcurrencyConflict && response.Error.Data is not AppendConflictDto;
}
