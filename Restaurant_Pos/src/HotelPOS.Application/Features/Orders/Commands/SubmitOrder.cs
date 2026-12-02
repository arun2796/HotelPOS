using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

public sealed record SubmitOrderCommand(int Id) : ICommand<OrderDetailDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

internal sealed class SubmitOrderHandler : ICommandHandler<SubmitOrderCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly TableOccupancyService _occupancy;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly TicketFactory _tickets;
    private readonly KitchenSync _kitchen;
    private readonly TableEvents _tableEvents;
    private readonly OrderStock _stock;
    private readonly ChairLifecycle _chairs;

    public SubmitOrderHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        TicketFactory tickets,
        KitchenSync kitchen,
        TableEvents tableEvents,
        OrderStock stock,
        TableOccupancyService occupancy,
        ChairLifecycle chairs)
    {
        _chairs = chairs;
        _occupancy = occupancy;
        _stock = stock;
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _events = events;
        _tickets = tickets;
        _kitchen = kitchen;
        _tableEvents = tableEvents;
    }

    private async Task<AppError?> CheckPortionsStillOnSaleAsync(Order order, CancellationToken cancellationToken)
    {
        var named = order.Items.Where(i => i.PortionName is not null).ToList();
        if (named.Count == 0)
        {
            return null;
        }

        var ids = named.Where(i => i.PortionId is not null).Select(i => i.PortionId!.Value).Distinct().ToList();
        var onSale = await _db.MenuItemPortions.AsNoTracking().Where(p => ids.Contains(p.Id) && p.IsActive).Select(p => p.Id).ToListAsync(cancellationToken);
        foreach (var line in named)
        {
            // PortionId is cleared when the admin deletes the portion; the frozen name stays.
            if (line.PortionId is not { } portionId || !onSale.Contains(portionId))
            {
                var dish = line.ItemName.EndsWith(ItemDisplayName.ParcelSuffix, StringComparison.Ordinal) ? line.ItemName[..^ItemDisplayName.ParcelSuffix.Length] : line.ItemName;
                return AppErrors.Validation("items", $"{dish} ({line.PortionName}) is no longer available. Choose another portion.");
            }
        }

        return null;
    }

    public async Task<Result<OrderDetailDto>> Handle(SubmitOrderCommand command, CancellationToken cancellationToken)
    {
        var id = command.Id;
        // One party at a time per table: a draft that gave its chairs up may take chairs again below.
        var lockTableId = await _db.Orders.AsNoTracking().Where(o => o.Id == id).Select(o => o.TableId).FirstOrDefaultAsync(cancellationToken);
        if (lockTableId is { } toLock)
        {
            await _db.LockTableAsync(toLock, cancellationToken);
        }

        var (order, error) = await _orders.LoadForChangeAsync(id, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        if (order!.Status != OrderStatus.Draft)
        {
            return AppErrors.InvalidState($"Order {order.OrderNumber} was already sent to the kitchen.", await _orders.GetDetailAsync(id, cancellationToken));
        }

        if (order.Items.Count == 0)
        {
            return AppErrors.BusinessRule("Add at least one item before sending the order.");
        }

        // A held draft may be sent without being saved again first, so a line whose portion was switched off or deleted since it was
        // added is refused here too: it is never sent to the kitchen, and never switched to another portion.
        if (await CheckPortionsStillOnSaleAsync(order, cancellationToken) is { } portionError)
        {
            return portionError;
        }

        // A draft whose hold ran out (BD-02) kept its dishes but gave its chairs up: take chairs again, or say which ones are gone.
        if (order.Table is { } seatTable && order.OrderType == OrderType.DineIn)
        {
            var waiterName = await _orders.WaiterNameAsync(order.WaiterId, cancellationToken);
            var reacquired = await _chairs.ReacquireChairsAsync(order, seatTable, waiterName, cancellationToken);
            if (reacquired.IsFailure)
            {
                return reacquired.Error!;
            }
        }

        // The draft cart is checked again here: the supervisor may have run an item out since it was added.
        var outOfStock = await _stock.ReserveAsync(order.Items, cancellationToken, order.Id);
        if (outOfStock is not null)
        {
            return outOfStock;
        }

        order.Submit(_clock.UtcNow);
        await _chairs.RefreshDraftHoldAsync(order, startHold: false, cancellationToken);
        var table = order.Table;
        var tickets = await _tickets.CreateAsync(order, 1, cancellationToken);
        _db.KitchenOrders.AddRange(tickets);
        if (table is not null)
        {
            await _occupancy.RecomputeAsync(table, cancellationToken);
        }
        var tableLabel = OrderChannels.TableLabel(order.OrderType, order.OrderNumber, table?.Code);
        _audit.Add(AuditActions.OrderSubmitted, nameof(Order), order.Id.ToString(),
            newValues: new { order.OrderNumber, Table = tableLabel, Items = order.Items.Count });

        var result = await _orders.SaveAsync(order, cancellationToken);
        if (result.IsSuccess)
        {
            if (table is not null)
            {
                _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table, order.OrderNumber));
            }
            _afterCommit.Enqueue(() => _events.PublishCreatedAsync(order, tableLabel));
            _afterCommit.Enqueue(() => _kitchen.PublishAsync(order, table, new KitchenChange(order.Status, order.Status, table?.Status ?? TableStatus.Available, table?.Status ?? TableStatus.Available),
                tickets, Array.Empty<KitchenOrder>(), Array.Empty<string>()));
        }

        return result;
    }
}
