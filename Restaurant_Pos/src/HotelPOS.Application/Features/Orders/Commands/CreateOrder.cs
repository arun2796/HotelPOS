using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

// IdempotencyKey: the request's Idempotency-Key when it came through the API, stored on the order (see Order.IdempotencyKey).
// SeatedParty: set by SeatParty only; the empty draft that seats a party does not time out like an abandoned cart (BD-02, FLR-012).
public sealed record CreateOrderCommand(CreateOrderRequest Input, Guid? IdempotencyKey = null, bool SeatedParty = false)
    : ICommand<OrderDetailDto>, IHasInput<CreateOrderRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class CreateOrderRequestValidator : AbstractValidator<CreateOrderRequest>
{
    public CreateOrderRequestValidator()
    {
        RuleFor(x => x.OrderType).IsInEnum();
        RuleFor(x => x.TableId)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Select a table.")
            .GreaterThan(0).WithMessage("Select a table.")
            .When(x => x.OrderType == OrderType.DineIn);
        RuleFor(x => x.TableId).Null().When(x => x.OrderType != OrderType.DineIn).WithMessage("Takeaway and delivery orders must not specify a table.");
        RuleFor(x => x.CustomerName).NotEmpty().When(x => x.OrderType == OrderType.Delivery).WithMessage("Customer name is required for delivery.");
        RuleFor(x => x.CustomerPhone).NotEmpty().When(x => x.OrderType == OrderType.Delivery).WithMessage("Customer phone is required for delivery.");
        RuleFor(x => x.DeliveryAddress).NotEmpty().When(x => x.OrderType == OrderType.Delivery).WithMessage("Delivery address is required for delivery.");
        RuleFor(x => x.GuestCount).InclusiveBetween(FloorLimits.MinGuests, FloorLimits.MaxGuests);
        RuleFor(x => x.Notes).MaximumLength(OrderLimits.NotesMaxLength);
        RuleFor(x => x.CustomerName).MaximumLength(OrderLimits.CustomerNameMaxLength);
        RuleFor(x => x.CustomerPhone).MaximumLength(OrderLimits.CustomerPhoneMaxLength);
        RuleFor(x => x.DeliveryAddress).MaximumLength(OrderLimits.DeliveryAddressMaxLength);
        RuleFor(x => x.DeliveryNotes).MaximumLength(OrderLimits.NotesMaxLength);
        RuleFor(x => x.Items).NotNull().Must(i => i.Count <= OrderLimits.MaxItemsPerRequest);
        RuleForEach(x => x.Items).SetValidator(new OrderItemInputValidator());
    }
}

internal sealed class CreateOrderHandler : ICommandHandler<CreateOrderCommand, OrderDetailDto>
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
    private readonly ChairLifecycle _chairs;
    private readonly OrderStock _stock;
    private readonly TableOccupancyService _occupancy;
    private readonly TableGroups _groups;

    public CreateOrderHandler(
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
        ChairLifecycle chairs,
        OrderStock stock,
        TableOccupancyService occupancy,
        TableGroups groups)
    {
        _stock = stock;
        _groups = groups;
        _occupancy = occupancy;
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
        _chairs = chairs;
    }

    // The empty draft that holds a party's chairs after a keypad Occupy or SeatParty, if it is this waiter's: no dish yet, real chairs held.
    private async Task<Order?> FindSeatedDraftAsync(int orderId, CancellationToken cancellationToken)
    {
        var draft = await _db.Orders
            .Include(o => o.Items)
            .Include(o => o.OrderChairs).ThenInclude(oc => oc.Chair)
            .FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        return draft is { Status: OrderStatus.Draft } && draft.WaiterId == _orders.UserId && !draft.ActiveItems.Any() && draft.OrderChairs.Any(oc => oc.IsActive)
            ? draft
            : null;
    }

    public async Task<Result<OrderDetailDto>> Handle(CreateOrderCommand command, CancellationToken cancellationToken)
    {
        var request = command.Input;

        // The same request again, after its first attempt committed without the client hearing back (timeout during
        // COMMIT, server stopped right after): that order exists, so answer with it instead of creating a second one.
        if (command.IdempotencyKey is { } key)
        {
            var existing = await _db.Orders.AsNoTracking().Where(o => o.IdempotencyKey == key).Select(o => (int?)o.Id).FirstOrDefaultAsync(cancellationToken);
            if (existing is { } existingOrderId)
            {
                return await _orders.GetAsync(existingOrderId, cancellationToken);
            }
        }

        Table? table = null;
        string? normalizedBillLetter = BillLetterHelper.Normalize(request.BillLetter);
        var hasChairSelection = request.ChairIds.Count > 0 || request.ChairNumbers.Count > 0 || request.ChairRefs.Count > 0;
        var allocatedChairIds = new List<int>();
        TableGroup? group = null;
        Order? seatedDraft = null; // the empty draft a keypad Occupy / SeatParty left on this table (FLR-002): the first order takes it over
        if (request.OrderType == OrderType.DineIn)
        {
            // Seat one group at a time per table (TC5, FLR-010): wait for any group being seated right now, then read the table and its chairs.
            if (request.TableId is { } lockTableId)
            {
                await _db.LockTableAsync(lockTableId, cancellationToken);
            }

            table = await _db.Tables.Include(t => t.CurrentOrder).Include(t => t.Chairs).FirstOrDefaultAsync(t => t.Id == request.TableId, cancellationToken);
            if (table is null)
            {
                return AppErrors.Validation("tableId", "The selected table does not exist.");
            }

            // A party seated with the keypad Occupy (or SeatParty) holds an empty draft with real chairs. When the same waiter now orders for
            // that table without naming chairs, the order is that party's order: it is filled in, not started a second time (FLR-002).
            if (!hasChairSelection && normalizedBillLetter is null && table.CurrentOrderId is { } seatedId)
            {
                seatedDraft = await FindSeatedDraftAsync(seatedId, cancellationToken);
            }

            // Joined tables (MT2): the order of the party lives on the primary table. A joined table never starts an order of its own,
            // and the primary never starts a second one while the party is there.
            group = await _groups.FindByMemberAsync(table.Id, cancellationToken);
            if (group is not null)
            {
                if (group.PrimaryTableId != table.Id)
                {
                    var ownOrder = await _db.Orders.AsNoTracking().AnyAsync(o => o.TableId == table.Id
                        && o.Status != OrderStatus.Paid && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled, cancellationToken);
                    if (ownOrder)
                    {
                        return new AppError(Contracts.Common.ErrorCodes.TableGroupHasSeparateOrder,
                            $"Table {table.Code} has an order of its own besides the one of the joined tables. Combine the orders first.");
                    }

                    var partySummary = group.PrimaryOrderId is { } partyId ? await _orders.SummaryAsync(partyId, cancellationToken) : null;
                    return AppErrors.TableNotAvailable(table.Code, (object?)partySummary ?? TableMapping.ToDto(table));
                }

                if (group.PrimaryOrder is { } party && party.Id != seatedDraft?.Id
                    && (OrderStateMachine.IsActive(party.Status) || table.Chairs.Any(c => c.Status == ChairStatus.PaidSeated)))
                {
                    return AppErrors.TableNotAvailable(table.Code, await _orders.SummaryAsync(party.Id, cancellationToken));
                }
            }

            if (normalizedBillLetter is not null)
            {
                var allowedLetters = BillLetterHelper.LettersForCapacity(table.Capacity);
                if (!allowedLetters.Contains(normalizedBillLetter, StringComparer.OrdinalIgnoreCase))
                {
                    return AppErrors.Validation("billLetter", $"Bill letter '{normalizedBillLetter}' is not valid for Table {table.Code} ({table.Capacity} chairs).");
                }

                var letterTaken = await _db.Orders.AsNoTracking()
                    .AnyAsync(o => o.TableId == table.Id
                        && o.BillLetter == normalizedBillLetter
                        && o.Status != OrderStatus.Paid
                        && o.Status != OrderStatus.Completed
                        && o.Status != OrderStatus.Cancelled, cancellationToken);
                if (letterTaken)
                {
                    return new AppError(Contracts.Common.ErrorCodes.ConcurrencyConflict, $"Bill {normalizedBillLetter} on Table {table.Code} was just taken.");
                }
            }

            if (hasChairSelection || normalizedBillLetter is not null)
            {
                if (!table.IsActive || table.IsMerged || table.Status == TableStatus.OutOfService)
                {
                    return AppErrors.TableNotAvailable(table.Code, TableMapping.ToDto(table));
                }

                if (normalizedBillLetter is null)
                {
                    var usedLetters = await _db.Orders.AsNoTracking()
                        .Where(o => o.TableId == table.Id
                            && o.BillLetter != null
                            && o.Status != OrderStatus.Paid
                            && o.Status != OrderStatus.Completed
                            && o.Status != OrderStatus.Cancelled)
                        .Select(o => o.BillLetter)
                        .ToListAsync(cancellationToken);
                    normalizedBillLetter = BillLetterHelper.FirstAvailableLetter(table.Capacity, usedLetters);
                }
            }
            else
            {
                if (seatedDraft is null && table.CurrentOrderId is { } existingId)
                {
                    return AppErrors.TableNotAvailable(table.Code, await _orders.SummaryAsync(existingId, cancellationToken));
                }

                if (seatedDraft is null && !table.CanTakeNewOrder)
                {
                    return AppErrors.TableNotAvailable(table.Code, TableMapping.ToDto(table));
                }

                if (seatedDraft is not null)
                {
                    normalizedBillLetter = seatedDraft.BillLetter;
                }
                else
                {
                    var usedLetters = await _db.Orders.AsNoTracking()
                        .Where(o => o.TableId == table.Id
                            && o.BillLetter != null
                            && o.Status != OrderStatus.Paid
                            && o.Status != OrderStatus.Completed
                            && o.Status != OrderStatus.Cancelled)
                        .Select(o => o.BillLetter)
                        .ToListAsync(cancellationToken);
                    normalizedBillLetter = BillLetterHelper.FirstAvailableLetter(table.Capacity, usedLetters);
                }
            }

            var seats = table.Capacity + await _db.Tables.Where(t => t.MergedIntoTableId == table.Id).SumAsync(t => t.Capacity, cancellationToken);
            if (request.GuestCount > seats)
            {
                return AppErrors.Validation("guestCount", $"Table {table.Code} has {seats} seats, so {request.GuestCount} guests do not fit. Merge another table for a bigger party.");
            }

            if (!hasChairSelection)
            {
                // No chairs named: the group gets guest-count free chairs, or the order is refused (FLR-002). A seated party that already
                // holds chairs only needs the ones it still lacks (a party of two keyed in, then a merge, then ten guests ordering).
                var held = seatedDraft?.OrderChairs.Count(oc => oc.IsActive) ?? 0;
                var wanted = Math.Max(request.GuestCount - held, seatedDraft is null ? request.GuestCount : 0);
                if (wanted > 0)
                {
                    var allocation = group is not null && group.ActiveMembers.Count() > 1
                        ? _chairs.AllocateGroupChairs(group.ActiveMembers.OrderBy(m => m.IsPrimary ? 0 : 1).ThenBy(m => m.TableId).Select(m => m.Table!).ToList(), wanted)
                        : _chairs.AllocateFreeChairs(table, wanted, atLeastOne: seats > table.Capacity);
                    if (allocation.IsFailure)
                    {
                        return allocation.Error!;
                    }

                    allocatedChairIds.AddRange(allocation.Value);
                }
            }
        }

        var items = await _itemFactory.CreateAsync(request.Items, table?.Id, cancellationToken);
        if (items.IsFailure)
        {
            return items.Error!;
        }

        if (request.Submit && items.Value.Count == 0)
        {
            return AppErrors.BusinessRule("Add at least one item before sending the order.");
        }

        if (request.Submit)
        {
            var outOfStock = await _stock.ReserveAsync(items.Value, cancellationToken);
            if (outOfStock is not null)
            {
                return outOfStock;
            }
        }

        var itemChairScope = new List<int>();
        var now = _clock.UtcNow;
        var order = seatedDraft ?? (request.OrderType == OrderType.DineIn
            ? new Order(table!, _orders.UserId, request.GuestCount, request.Notes)
            : new Order(request.OrderType, _orders.UserId, request.GuestCount, request.Notes,
                request.CustomerName, request.CustomerPhone, request.DeliveryAddress, request.DeliveryNotes));
        if (seatedDraft is not null)
        {
            order.UpdateDetails(request.GuestCount, request.Notes);
            itemChairScope.AddRange(order.OrderChairs.Where(oc => oc.IsActive).Select(oc => oc.ChairId));
        }

        order.SetBillLetter(normalizedBillLetter);
        order.ReplaceDraftItems(items.Value);
        _stock.LinkPending(order);
        order.RecordCreationKey(command.IdempotencyKey);
        if (request.Submit)
        {
            order.Submit(now);
        }

        if (table != null)
        {
            if (hasChairSelection)
            {
                var waiterName = await _orders.WaiterNameAsync(_orders.UserId, cancellationToken);
                var occupyResult = await _chairs.ResolveAndOccupyAsync(order, table, request.ChairIds, request.ChairNumbers, waiterName, cancellationToken, request.ReservationId, request.ChairRefs);
                if (occupyResult.IsFailure)
                {
                    return occupyResult.Error!;
                }

                table.EnsureCanTakeChairOrder();
                itemChairScope = occupyResult.Value.Select(c => c.Id).ToList();
            }
            else
            {
                if (seatedDraft is null)
                {
                    table.EnsureCanTakeNewOrder();
                }

                if (allocatedChairIds.Count > 0)
                {
                    var waiterName = await _orders.WaiterNameAsync(_orders.UserId, cancellationToken);
                    var allocated = await _chairs.ResolveAndOccupyAsync(order, table, allocatedChairIds, Array.Empty<int>(), waiterName, cancellationToken);
                    if (allocated.IsFailure)
                    {
                        return allocated.Error!;
                    }

                    itemChairScope = allocated.Value.Select(c => c.Id).ToList();
                }
            }
        }

        if (table != null)
        {
            await _chairs.RefreshDraftHoldAsync(order, startHold: !command.SeatedParty, cancellationToken);
        }

        // A dish may be tagged to one of this group's own chairs, never to another group's or another table's (FLR-020).
        var wrongChair = await ServingChairs.CheckAndLabelAsync(_db, order.Items.ToList(), itemChairScope, cancellationToken);
        if (wrongChair is not null)
        {
            return wrongChair;
        }

        if (group is not null)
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

        if (seatedDraft is null)
        {
            _db.Orders.Add(order);
        }

        if (table != null)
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
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_OrderChairs_ChairId_Active", StringComparison.OrdinalIgnoreCase) == true)
        {
            _db.ChangeTracker.Clear();
            return await _chairs.ConflictAfterRaceAsync(request.TableId ?? 0, request.ChairIds.Concat(itemChairScope).Distinct().ToList(), request.ChairNumbers, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_Orders_TableId_BillLetter_Active", StringComparison.OrdinalIgnoreCase) == true)
        {
            _db.ChangeTracker.Clear();
            return new AppError(Contracts.Common.ErrorCodes.ConcurrencyConflict, $"Bill {normalizedBillLetter} was just taken by another waiter.");
        }
        catch (DbUpdateConcurrencyException)
        {
            if (table != null)
            {
                var current = await _db.Tables.AsNoTracking().FirstAsync(t => t.Id == table.Id, cancellationToken);
                return AppErrors.TableNotAvailable(current.Code,
                    current.CurrentOrderId is { } id ? await _orders.SummaryAsync(id, cancellationToken) : TableMapping.ToDto(current));
            }
            throw;
        }

        var tableLabel = OrderChannels.TableLabel(order.OrderType, order.OrderNumber, table?.Code);
        var created = new List<KitchenOrder>();
        if (request.Submit)
        {
            // The tickets and the audit entry need the generated id and number.
            created = await _tickets.CreateAsync(order, 1, cancellationToken);
            TicketFactory.ServeWhenNoKitchenWork(order, created, _clock.UtcNow);
            _db.KitchenOrders.AddRange(created);
            _audit.Add(AuditActions.OrderSubmitted, nameof(Order), order.Id.ToString(),
                newValues: new { order.OrderNumber, Table = tableLabel, Items = order.Items.Count });
            await _db.SaveChangesAsync(cancellationToken);
        }

        if (table != null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table, order.OrderNumber));
        }

        if (request.Submit)
        {
            _afterCommit.Enqueue(() => _events.PublishCreatedAsync(order, tableLabel));
            _afterCommit.Enqueue(() => _kitchen.PublishAsync(order, table, new KitchenChange(order.Status, order.Status, table?.Status ?? TableStatus.Available, table?.Status ?? TableStatus.Available),
                created, Array.Empty<KitchenOrder>(), Array.Empty<string>()));
        }

        return await _orders.GetAsync(order.Id, cancellationToken);
    }
}
