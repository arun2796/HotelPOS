using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

// A new batch for an order that is already with the kitchen.
// IdempotencyKey: the request's Idempotency-Key when it came through the API, remembered on the order (Order.LastAppendKey).
public sealed record AppendOrderItemsCommand(int Id, AppendOrderItemsRequest Input, Guid? IdempotencyKey = null)
    : ICommand<OrderDetailDto>, IHasInput<AppendOrderItemsRequest>, IRequirePermission, IAuditedCommand, IRetryOnConflict
{
    public string Permission => Permissions.OrdersCreate;

    public bool RetryOnConflict => IdempotencyKey is not null;

    public int OrderId => Id;
}

public sealed class AppendOrderItemsRequestValidator : AbstractValidator<AppendOrderItemsRequest>
{
    public AppendOrderItemsRequestValidator()
    {
        RuleFor(x => x.Items).NotEmpty().WithMessage("Add at least one item.").Must(i => i.Count <= OrderLimits.MaxItemsPerRequest);
        RuleForEach(x => x.Items).SetValidator(new OrderItemInputValidator());
    }
}

internal sealed class AppendOrderItemsHandler : ICommandHandler<AppendOrderItemsCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly OrderItemFactory _itemFactory;
    private readonly TicketFactory _tickets;
    private readonly KitchenSync _kitchen;
    private readonly OrderStock _stock;
    private readonly IClock _clock;

    public AppendOrderItemsHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        OrderSteps orders,
        OrderEvents events,
        OrderItemFactory itemFactory,
        TicketFactory tickets,
        KitchenSync kitchen,
        OrderStock stock,
        IClock clock)
    {
        _stock = stock;
        _clock = clock;
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _orders = orders;
        _events = events;
        _itemFactory = itemFactory;
        _tickets = tickets;
        _kitchen = kitchen;
    }

    // AO3: what an append says about an order that is not with the kitchen. The data names the reason (AppendConflictDto) so the client
    // keeps its cart: withdraw the bill request, ask a manager to reopen the invoice, or add a supplemental order.
    private async Task<AppError> RefusedByStateAsync(Order order, CancellationToken cancellationToken)
    {
        switch (order.Status)
        {
            case OrderStatus.BillRequested:
                return AppErrors.WithdrawBillFirst(order.OrderNumber, _orders.AppendConflict(order, AppendConflictReasons.BillRequested));
            case OrderStatus.Billed:
                var hasPayment = await _db.Bills.AsNoTracking()
                    .AnyAsync(b => b.OrderId == order.Id && b.Status != BillStatus.Voided && b.PaidAmount > 0, cancellationToken);
                return hasPayment
                    ? AppErrors.OrderPaid(order.OrderNumber, _orders.AppendConflict(order, AppendConflictReasons.Paid))
                    : AppErrors.InvoiceFinalized(order.OrderNumber, _orders.AppendConflict(order, AppendConflictReasons.InvoiceFinalized));
            case OrderStatus.Paid or OrderStatus.Completed:
                return AppErrors.OrderPaid(order.OrderNumber, _orders.AppendConflict(order, AppendConflictReasons.Paid));
            default:
                return AppErrors.OrderLocked($"Order {order.OrderNumber} is {order.Status} and can no longer take items.", _orders.AppendConflict(order, AppendConflictReasons.Closed));
        }
    }

    public async Task<Result<OrderDetailDto>> Handle(AppendOrderItemsCommand command, CancellationToken cancellationToken)
    {
        var (id, request) = (command.Id, command.Input);
        var (order, error) = await _orders.LoadForChangeAsync(id, cancellationToken);
        if (error is not null)
        {
            // Locked by another user: say how the order stands, so the client keeps its cart and can review and resend (ORD-010).
            return error.Code == ErrorCodes.OrderLocked && error.Data is OrderDetailDto current
                ? error with
                {
                    Data = new AppendConflictDto
                    {
                        OrderRowVersion = current.RowVersion,
                        Reason = AppendConflictReasons.Locked,
                        CurrentItemsCount = current.Items.Count(i => i.Status != OrderItemStatus.Cancelled),
                    },
                }
                : error;
        }

        // The same request again, after its first attempt committed without the client hearing back: the batch is
        // already with the kitchen, so answer with the order as it is instead of appending it a second time. Every
        // key is remembered (OrderBatchKeys), not only the latest, so an older append retried after a newer one is
        // recognised too (ORD-001). LastAppendKey still answers for rows written before that table existed.
        if (command.IdempotencyKey is { } key)
        {
            var known = await _db.OrderBatchKeys.AsNoTracking()
                .Where(k => k.IdempotencyKey == key)
                .Select(k => (int?)k.OrderId)
                .FirstOrDefaultAsync(cancellationToken);
            if (known is { } knownOrderId && knownOrderId != order!.Id)
            {
                return AppErrors.Duplicate("This request key was already used for a different order.");
            }

            if (known is not null || order!.WasAppendedWith(key))
            {
                return await _orders.GetAsync(order!.Id, cancellationToken);
            }
        }

        if (order!.Status == OrderStatus.Draft)
        {
            return AppErrors.InvalidState("The order is still a draft: change its items instead.");
        }

        if (!OrderStateMachine.IsInKitchenBand(order.Status))
        {
            return await RefusedByStateAsync(order, cancellationToken);
        }

        var items = await _itemFactory.CreateAsync(request.Items, order.TableId, order.ActiveItems.Select(i => i.SeatCode), cancellationToken);
        if (items.IsFailure)
        {
            return items.Error!;
        }

        var wrongChair = await HotelPOS.Application.Features.Floor.ServingChairs.CheckAndLabelAsync(_db,
            items.Value, order.OrderChairs.Where(oc => oc.IsActive).Select(oc => oc.ChairId).ToList(), cancellationToken);
        if (wrongChair is not null)
        {
            return wrongChair;
        }

        // "Process" commits the dishes: the kitchen's count goes down, or the captain is told something ran out.
        var outOfStock = await _stock.ReserveAsync(items.Value, cancellationToken, order.Id);
        if (outOfStock is not null)
        {
            return outOfStock;
        }

        var batch = order.AppendBatch(items.Value);
        order.RecordAppendKey(command.IdempotencyKey);
        if (command.IdempotencyKey is { } appendKey)
        {
            // Same transaction as the batch: the key is committed with it or not at all; a concurrent duplicate
            // collides on the primary key and is answered as a conflict.
            _db.OrderBatchKeys.Add(new OrderBatchKey(appendKey, order.Id, batch, _clock.UtcNow));
        }

        _db.Entry(order).State = EntityState.Modified;
        var existing = await _kitchen.LoadTicketsAsync(order.Id, cancellationToken);
        var created = await _tickets.CreateAsync(order, batch, cancellationToken);
        _db.KitchenOrders.AddRange(created);
        var table = order.Table!;
        var change = await _kitchen.RecomputeAsync(order, existing.Concat(created).ToList(), table, cancellationToken);
        _audit.Add(AuditActions.OrderItemsAppended, nameof(Order), order.Id.ToString(),
            newValues: new { order.OrderNumber, Batch = batch, Items = items.Value.Select(i => new { i.ItemName, i.Quantity }).ToList() });

        var result = await _orders.SaveAsync(order, cancellationToken);
        if (result.IsSuccess)
        {
            _afterCommit.Enqueue(() => _events.PublishUpdatedAsync(order, OrderChangeTypes.ItemsAppended));
            _afterCommit.Enqueue(() => _kitchen.PublishAsync(order, table, change, created, Array.Empty<KitchenOrder>(), Array.Empty<string>()));
        }

        return result;
    }
}
