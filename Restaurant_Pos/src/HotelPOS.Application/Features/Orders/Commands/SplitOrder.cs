using System.Globalization;
using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

public sealed record SplitOrderCommand(int OrderId, SplitOrderRequest Input)
    : ICommand<SplitOrderResponseDto>, IHasInput<SplitOrderRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class SplitOrderRequestValidator : AbstractValidator<SplitOrderRequest>
{
    public SplitOrderRequestValidator()
    {
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Parts).InclusiveBetween(2, 12).When(x => x.Mode == SplitOrderMode.EqualShare);
    }
}

internal sealed class SplitOrderHandler : ICommandHandler<SplitOrderCommand, SplitOrderResponseDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly TableEvents _tableEvents;

    public SplitOrderHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        TableEvents tableEvents)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _events = events;
        _tableEvents = tableEvents;
    }

    public async Task<Result<SplitOrderResponseDto>> Handle(SplitOrderCommand command, CancellationToken cancellationToken)
    {
        var req = command.Input;
        // Ownership and the edit lock like every other order change: another waiter's order is split by a manager only (FLR-008).
        var (loaded, loadError) = await _orders.LoadForChangeAsync(command.OrderId, cancellationToken);
        if (loadError is not null)
        {
            return loadError;
        }

        var source = loaded!;
        var editLocked = await _orders.EditLockErrorAsync(source, cancellationToken);
        if (editLocked is not null)
        {
            return editLocked;
        }

        if (OrderStateMachine.IsTerminal(source.Status) || source.Status is OrderStatus.Paid or OrderStatus.BillRequested or OrderStatus.Billed)
        {
            return AppErrors.OrderLocked($"Order {source.OrderNumber} is {source.Status} and cannot be split.");
        }

        var hasBill = await _db.Bills.AsNoTracking().AnyAsync(b => b.OrderId == source.Id && b.Status != BillStatus.Voided, cancellationToken);
        if (hasBill)
        {
            return AppErrors.OrderLocked($"Order {source.OrderNumber} already has an active bill. Void or reopen the bill before splitting.");
        }

        var activeItems = source.ActiveItems.ToList();
        if (activeItems.Count == 0)
        {
            return AppErrors.Validation("orderId", $"Order {source.OrderNumber} has no active items to split.");
        }

        var now = _clock.UtcNow;
        var createdOrders = new List<Order>();

        switch (req.Mode)
        {
            case SplitOrderMode.ByChair:
            {
                var targetChairIds = req.SelectedChairIds.Distinct().ToHashSet();
                List<List<int>> splitChairGroups;
                if (targetChairIds.Count > 0)
                {
                    splitChairGroups = new List<List<int>> { targetChairIds.ToList() };
                }
                else
                {
                    var distinctChairIds = activeItems
                        .Where(i => i.ChairId.HasValue)
                        .Select(i => i.ChairId!.Value)
                        .Distinct()
                        .OrderBy(id => id)
                        .ToList();
                    if (distinctChairIds.Count < 2)
                    {
                        return AppErrors.Validation("selectedChairIds", "Specify chairs or have items on at least two chairs to split by chair.");
                    }

                    splitChairGroups = distinctChairIds.Skip(1).Select(id => new List<int> { id }).ToList();
                }

                foreach (var groupChairIds in splitChairGroups)
                {
                    var groupSet = groupChairIds.ToHashSet();
                    var itemsToMove = activeItems.Where(i => i.ChairId.HasValue && groupSet.Contains(i.ChairId.Value)).ToList();
                    if (itemsToMove.Count == 0)
                    {
                        return AppErrors.Validation("selectedChairIds", "No active items belong to the selected chairs.");
                    }

                    if (itemsToMove.Count == source.ActiveItems.Count())
                    {
                        return AppErrors.Validation("selectedChairIds", "At least one item must stay on the original order.");
                    }

                    var child = Order.CreateSplitChild(source, Math.Max(1, groupChairIds.Count), now);
                    _db.Orders.Add(child);
                    createdOrders.Add(child);

                    foreach (var item in itemsToMove)
                    {
                        source.ReleaseItem(item);
                        child.AbsorbItem(item);
                    }

                    var chairsToMove = source.OrderChairs.Where(oc => oc.IsActive && groupSet.Contains(oc.ChairId)).ToList();
                    foreach (var oc in chairsToMove)
                    {
                        source.ReleaseOrderChair(oc);
                        oc.ReassignOrder(child);
                        child.AttachOrderChair(oc);
                    }
                }

                break;
            }

            case SplitOrderMode.SelectedItems:
            {
                var moveIds = req.SelectedItemIds.Distinct().ToHashSet();
                if (moveIds.Count == 0)
                {
                    return AppErrors.Validation("selectedItemIds", "Select at least one item to move to the split order.");
                }

                var itemsToMove = activeItems.Where(i => moveIds.Contains(i.Id)).ToList();
                if (itemsToMove.Count == 0 || itemsToMove.Count == activeItems.Count)
                {
                    return AppErrors.Validation("selectedItemIds", "Select between 1 and all-minus-1 items to split.");
                }

                var child = Order.CreateSplitChild(source, 1, now);
                _db.Orders.Add(child);
                createdOrders.Add(child);

                foreach (var item in itemsToMove)
                {
                    source.ReleaseItem(item);
                    child.AbsorbItem(item);
                }

                break;
            }

            case SplitOrderMode.EqualShare:
            {
                var parts = Math.Max(2, req.Parts);
                var total = source.ApproxSubtotal;
                var perPart = Math.Round(total / parts, 2, MidpointRounding.AwayFromZero);
                var remainder = total - (perPart * parts);
                var template = activeItems[0];

                var firstShareItem = new OrderItem(
                    template.MenuItemId,
                    $"Equal Share 1/{parts} (Order #{source.OrderNumber})",
                    perPart + remainder,
                    1,
                    notes: null,
                    template.TaxId,
                    template.TaxRatePercent,
                    template.PreparationStationId,
                    Array.Empty<OrderItemModifier>());
                source.ReplaceActiveItemsWithSingleLine(_orders.UserId, $"Split equally across {parts} bills", firstShareItem);

                for (var partIndex = 2; partIndex <= parts; partIndex++)
                {
                    var child = Order.CreateSplitChild(source, 1, now);
                    var shareItem = new OrderItem(
                        template.MenuItemId,
                        $"Equal Share {partIndex}/{parts} (Order #{source.OrderNumber})",
                        perPart,
                        1,
                        notes: null,
                        template.TaxId,
                        template.TaxRatePercent,
                        template.PreparationStationId,
                        Array.Empty<OrderItemModifier>());
                    child.AbsorbItem(shareItem);
                    _db.Orders.Add(child);
                    createdOrders.Add(child);
                }

                break;
            }

            default:
                return AppErrors.Validation("mode", "Unsupported split mode.");
        }

        if (source.Table is { } splitTable && createdOrders.Count > 0)
        {
            var usedLetters = await _db.Orders.AsNoTracking()
                .Where(o => o.TableId == splitTable.Id
                    && o.BillLetter != null
                    && o.Status != OrderStatus.Paid
                    && o.Status != OrderStatus.Completed
                    && o.Status != OrderStatus.Cancelled)
                .Select(o => o.BillLetter!)
                .ToListAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(source.BillLetter) && !usedLetters.Contains(source.BillLetter, StringComparer.OrdinalIgnoreCase))
            {
                usedLetters.Add(source.BillLetter);
            }

            foreach (var child in createdOrders)
            {
                var nextLetter = BillLetterHelper.FirstAvailableLetter(splitTable.Capacity, usedLetters);
                if (!string.IsNullOrWhiteSpace(nextLetter))
                {
                    child.SetBillLetter(nextLetter);
                    usedLetters.Add(nextLetter);
                }
            }
        }

        await _db.SaveChangesAsync(cancellationToken);

        _audit.Add(AuditActions.OrderSplit, nameof(Order), source.Id.ToString(CultureInfo.InvariantCulture),
            newValues: new
            {
                SourceOrderNumber = source.OrderNumber,
                Mode = req.Mode.ToString(),
                CreatedOrderNumbers = createdOrders.Select(c => c.OrderNumber).ToList(),
            });

        await _db.SaveChangesAsync(cancellationToken);

        _afterCommit.Enqueue(async () =>
        {
            await _events.PublishUpdatedAsync(source, "Split");
            foreach (var child in createdOrders)
            {
                await _events.PublishUpdatedAsync(child, "Split");
                if (source.Table is not null)
                {
                    var childChairs = child.OrderChairs.Where(oc => oc.IsActive && oc.Chair is not null).Select(oc => oc.Chair!).ToList();
                    if (childChairs.Count > 0)
                    {
                        var waiter = await _orders.WaiterNameAsync(child.WaiterId, CancellationToken.None);
                        await _tableEvents.PublishChairChangesAsync(childChairs, source.Table.Code, child.Id, child.OrderNumber, waiter);
                    }
                }
            }
        });

        var sourceDto = await _orders.GetDetailAsync(source.Id, cancellationToken);
        var childDtos = new List<OrderDetailDto>(createdOrders.Count);
        foreach (var child in createdOrders)
        {
            if (await _orders.GetDetailAsync(child.Id, cancellationToken) is { } dto)
            {
                childDtos.Add(dto);
            }
        }

        return new SplitOrderResponseDto
        {
            SourceOrder = sourceDto!,
            ChildOrders = childDtos,
        };
    }
}
