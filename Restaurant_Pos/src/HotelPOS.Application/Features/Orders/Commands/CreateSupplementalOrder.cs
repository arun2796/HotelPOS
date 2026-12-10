using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

// More food for a party whose order is paid or part paid (AO3, ORD-008): a new order, linked to the paid one (ParentOrderId), with its
// own kitchen ticket and its own bill. The paid order, its invoice and its payments are never touched.
// A fully paid party that is still sitting hands its chairs to the new order (they go back from "paid, still seated" to occupied), and
// the new order keeps the bill letter. A part paid party has not finished with the bill yet: the new order shares the table, takes
// no chairs and no letter of its own, and the chairs stay with the first order until it is paid.
// IdempotencyKey: the request's Idempotency-Key, stored on the new order like a created order's, so a retry returns it.
public sealed record CreateSupplementalOrderCommand(int ParentOrderId, AppendOrderItemsRequest Input, Guid? IdempotencyKey = null)
    : ICommand<OrderDetailDto>, IHasInput<AppendOrderItemsRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

internal sealed class CreateSupplementalOrderHandler : ICommandHandler<CreateSupplementalOrderCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly OrderItemFactory _itemFactory;
    private readonly TicketFactory _tickets;
    private readonly KitchenSync _kitchen;
    private readonly TableEvents _tableEvents;
    private readonly OrderStock _stock;
    private readonly TableOccupancyService _occupancy;
    private readonly TableGroups _groups;

    public CreateSupplementalOrderHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        OrderItemFactory itemFactory,
        TicketFactory tickets,
        KitchenSync kitchen,
        TableEvents tableEvents,
        OrderStock stock,
        TableOccupancyService occupancy,
        TableGroups groups)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _events = events;
        _itemFactory = itemFactory;
        _tickets = tickets;
        _kitchen = kitchen;
        _tableEvents = tableEvents;
        _stock = stock;
        _occupancy = occupancy;
        _groups = groups;
    }

    public async Task<Result<OrderDetailDto>> Handle(CreateSupplementalOrderCommand command, CancellationToken cancellationToken)
    {
        // The same request again, after its first attempt committed without the client hearing back: that order exists.
        if (command.IdempotencyKey is { } key)
        {
            var existing = await _db.Orders.AsNoTracking().Where(o => o.IdempotencyKey == key).Select(o => (int?)o.Id).FirstOrDefaultAsync(cancellationToken);
            if (existing is { } existingId)
            {
                return await _orders.GetAsync(existingId, cancellationToken);
            }
        }

        // Chairs change hands below, so the table is locked first like every seating command (one party at a time per table).
        var lockTableId = await _db.Orders.AsNoTracking().Where(o => o.Id == command.ParentOrderId).Select(o => o.TableId).FirstOrDefaultAsync(cancellationToken);
        if (lockTableId is { } toLock)
        {
            await _db.LockTableAsync(toLock, cancellationToken);
        }

        var (parent, error) = await _orders.LoadForChangeAsync(command.ParentOrderId, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        var partPaid = false;
        if (parent!.Status == OrderStatus.Billed)
        {
            partPaid = await _db.Bills.AsNoTracking().AnyAsync(b => b.OrderId == parent.Id && b.Status != BillStatus.Voided && b.PaidAmount > 0, cancellationToken);
        }

        if (!partPaid && parent.Status is not (OrderStatus.Paid or OrderStatus.Completed))
        {
            return AppErrors.BusinessRule(parent.Status switch
            {
                OrderStatus.BillRequested => $"The bill for order {parent.OrderNumber} was requested. Withdraw the request and add items to the order.",
                OrderStatus.Billed => $"The invoice for order {parent.OrderNumber} is issued but nothing is paid. A manager can reopen the bill so you can add items to the order.",
                OrderStatus.Cancelled or OrderStatus.Draft => $"Order {parent.OrderNumber} is {parent.Status}: start a new order instead.",
                _ => $"Order {parent.OrderNumber} is still open: add items to it. A supplemental order follows an order that is paid.",
            });
        }

        // Dine-in: the party that paid must still be sitting (BD-01); once it has left, the next order is a new order.
        var table = parent.OrderType == OrderType.DineIn ? parent.Table : null;
        var heldChairs = parent.OrderChairs.Where(oc => oc.IsActive).ToList();
        if (table is not null && !partPaid && heldChairs.Count == 0)
        {
            return AppErrors.BusinessRule($"The party of order {parent.OrderNumber} has already left. Start a new order for the next guests.");
        }

        var items = await _itemFactory.CreateAsync(command.Input.Items, table?.Id, cancellationToken);
        if (items.IsFailure)
        {
            return items.Error!;
        }

        var wrongChair = await ServingChairs.CheckAndLabelAsync(_db, items.Value, partPaid ? Array.Empty<int>() : heldChairs.Select(oc => oc.ChairId).ToList(), cancellationToken);
        if (wrongChair is not null)
        {
            return wrongChair;
        }

        var outOfStock = await _stock.ReserveAsync(items.Value, cancellationToken);
        if (outOfStock is not null)
        {
            return outOfStock;
        }

        var now = _clock.UtcNow;
        var order = table is not null
            ? new Order(table, parent.WaiterId, parent.GuestCount, parent.Notes)
            : new Order(parent.OrderType, parent.WaiterId, parent.GuestCount, parent.Notes,
                parent.CustomerName, parent.CustomerPhone, parent.DeliveryAddress, parent.DeliveryNotes);
        try
        {
            order.MarkSupplementalOf(parent);
            order.SetBillLetter(partPaid ? null : parent.BillLetter);
            order.ReplaceDraftItems(items.Value);
            _stock.LinkPending(order);
            order.RecordCreationKey(command.IdempotencyKey);
            order.Submit(now);
        }
        catch (DomainException ex)
        {
            return new AppError(ex.Code, ex.Message);
        }

        if (table is not null && !partPaid)
        {
            foreach (var link in heldChairs)
            {
                link.Chair?.ResumeOrdering();
                parent.ReleaseOrderChair(link);
                link.ReassignOrder(order);
                order.AttachOrderChair(link);
            }

            if (parent.TableGroupId is not null && await _groups.FindByMemberAsync(table.Id, cancellationToken) is { } group)
            {
                try
                {
                    group.AttachOrder(order);
                }
                catch (DomainException ex)
                {
                    return TableGroups.ToError(ex);
                }
            }
        }

        _db.Orders.Add(order);
        if (table is not null)
        {
            await _occupancy.RecomputeAsync(table, cancellationToken);
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (PortionErrors.IsPortionGone(ex))
        {
            _db.ChangeTracker.Clear();
            return PortionErrors.NoLongerOffered();
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return AppErrors.Concurrency("order", await _orders.GetDetailAsync(parent.Id, cancellationToken));
        }

        var tableLabel = OrderChannels.TableLabel(order.OrderType, order.OrderNumber, table?.Code);
        var created = await _tickets.CreateAsync(order, 1, cancellationToken);
        TicketFactory.ServeWhenNoKitchenWork(order, created, _clock.UtcNow);
        _db.KitchenOrders.AddRange(created);
        _audit.Add(AuditActions.OrderSupplementalCreated, nameof(Order), order.Id.ToString(), newValues: new
        {
            order.OrderNumber,
            ParentOrderNumber = parent.OrderNumber,
            Table = tableLabel,
            Items = order.Items.Count,
            SharesChairs = !partPaid,
        });
        await _db.SaveChangesAsync(cancellationToken);

        if (table is not null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table, order.OrderNumber));
        }

        _afterCommit.Enqueue(() => _events.PublishCreatedAsync(order, tableLabel));
        _afterCommit.Enqueue(() => _kitchen.PublishAsync(order, table, new KitchenChange(order.Status, order.Status, table?.Status ?? TableStatus.Available, table?.Status ?? TableStatus.Available),
            created, Array.Empty<KitchenOrder>(), Array.Empty<string>()));
        return await _orders.GetAsync(order.Id, cancellationToken);
    }
}
