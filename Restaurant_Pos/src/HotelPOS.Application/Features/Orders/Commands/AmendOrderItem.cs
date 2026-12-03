using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Billing;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

// ORD-006 / ORD-007 / KIT-006: change a line that is already with the kitchen without touching the printed ticket. Each change
// adds a CANCEL or AMEND slip (KitchenVoidTicket + KitchenOrderAmendment) that the station prints (PRN-005).
//   New/Accepted ticket : the waiter who owns the order (or orders.cancel-any); a removed portion goes back on the stock count.
//   Preparing           : a reason, and a manager approval unless the user holds orders.cancel-any; removed food is written off.
//   Ready               : Cancel / QtyReduce only, with reason + approval as above; written off. Note/option fixes are refused.
//   Completed/Cancelled : refused.
public sealed record AmendOrderItemCommand(int Id, int ItemId, AmendItemRequest Input)
    : ICommand<OrderDetailDto>, IHasInput<AmendItemRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class AmendItemRequestValidator : AbstractValidator<AmendItemRequest>
{
    public AmendItemRequestValidator()
    {
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Reason).MaximumLength(OrderLimits.ReasonMaxLength);
        RuleFor(x => x.NewQuantity).NotNull().GreaterThanOrEqualTo(1).When(x => x.Kind == AmendKind.QtyReduce)
            .WithMessage("Enter the new, smaller quantity.");
        RuleFor(x => x.Disposition).IsInEnum().When(x => x.Disposition is not null);
        RuleFor(x => x.NewNote).MaximumLength(500);
        RuleFor(x => x.RemoveModifierIds).NotEmpty().When(x => x.Kind == AmendKind.ModifierFix)
            .WithMessage("Choose the options to remove.");
    }
}

internal sealed class AmendOrderItemHandler : ICommandHandler<AmendOrderItemCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly OrderSteps _orders;
    private readonly OrderEvents _events;
    private readonly KitchenSync _kitchen;
    private readonly OrderStock _stock;
    private readonly ManagerApprovals _approvals;
    private readonly KitchenAmendmentSlips _slips;

    public AmendOrderItemHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        OrderSteps orders,
        OrderEvents events,
        KitchenSync kitchen,
        OrderStock stock,
        ManagerApprovals approvals,
        KitchenAmendmentSlips slips)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _orders = orders;
        _events = events;
        _kitchen = kitchen;
        _stock = stock;
        _approvals = approvals;
        _slips = slips;
    }

    public async Task<Result<OrderDetailDto>> Handle(AmendOrderItemCommand command, CancellationToken cancellationToken)
    {
        var (id, itemId, request) = (command.Id, command.ItemId, command.Input);
        var order = await _orders.WithItems().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        var item = order?.Items.FirstOrDefault(i => i.Id == itemId);
        if (order is null || item is null)
        {
            return AppErrors.NotFound("Order item", itemId);
        }

        if (await _orders.EditLockErrorAsync(order, cancellationToken) is { } locked)
        {
            return locked;
        }

        if (!OrderStateMachine.IsInKitchenBand(order.Status))
        {
            return AppErrors.OrderLocked($"Order {order.OrderNumber} is {order.Status}; reopen the bill to change its items.", await _orders.GetDetailAsync(id, cancellationToken));
        }

        if (item.Status != OrderItemStatus.Sent)
        {
            return AppErrors.InvalidState($"{item.DisplayName} is not with the kitchen; change the draft instead.", await _orders.GetDetailAsync(id, cancellationToken));
        }

        var tickets = await _kitchen.LoadTicketsAsync(order.Id, cancellationToken);
        var ticket = tickets.FirstOrDefault(t => t.Items.Any(i => i.OrderItemId == itemId && !i.IsCancelled));
        if (ticket is null)
        {
            return AppErrors.InvalidState($"{item.DisplayName} is not on an open kitchen ticket.", await _orders.GetDetailAsync(id, cancellationToken));
        }

        var removesFood = request.Kind is AmendKind.Cancel or AmendKind.QtyReduce;
        if (request.Kind == AmendKind.QtyReduce && (request.NewQuantity is not { } q || q < 1 || q >= item.Quantity))
        {
            return AppErrors.Validation("newQuantity", $"The new quantity must be between 1 and {item.Quantity - 1}.");
        }

        var started = ticket.Status is KitchenOrderStatus.Preparing or KitchenOrderStatus.Ready;
        switch (ticket.Status)
        {
            case KitchenOrderStatus.Completed or KitchenOrderStatus.Cancelled:
                return AppErrors.InvalidState($"{item.DisplayName} is already {ticket.Status} and cannot be changed.", await _orders.GetDetailAsync(id, cancellationToken));
            case KitchenOrderStatus.Ready when !removesFood:
                return AppErrors.InvalidState($"{item.DisplayName} is already cooked; send a new item instead of changing it.", await _orders.GetDetailAsync(id, cancellationToken));
            case KitchenOrderStatus.New or KitchenOrderStatus.Accepted when !_orders.MayCancelAny && !await _orders.IsOwnerAsync(order, cancellationToken):
                return AppErrors.Forbidden("Only the waiter who took this order or a manager can change its items.");
        }

        if (started && string.IsNullOrWhiteSpace(request.Reason))
        {
            return AppErrors.Validation("reason", "Enter the reason: the kitchen has already started this dish.");
        }

        int? approverId = null;
        if (started && removesFood && !_orders.MayCancelAny)
        {
            if (request.Approval is null)
            {
                return AppErrors.Forbidden($"{item.DisplayName} is already {ticket.Status}. Only a manager can take it off the order.");
            }

            var approval = await _approvals.ApproveAsync(request.Approval, ApprovalActions.Void, $"Amend {ticket.Status.ToString().ToLowerInvariant()} item {item.DisplayName}", cancellationToken);
            if (approval.IsFailure)
            {
                return approval.Error!;
            }

            approverId = approval.Value;
        }

        var userId = _orders.UserId;
        var now = _clock.UtcNow;
        var oldQuantity = item.Quantity;
        var oldNote = item.Notes;
        var newQuantity = oldQuantity;
        var newNote = oldNote;
        // STK-001: Disposition = Waste writes the removed portion off even when the kitchen has not started; Restock never puts cooked food back.
        var wasteChoice = removesFood && request.Disposition == StockDisposition.Waste;
        var waste = removesFood && (started || wasteChoice);
        var changeType = OrderChangeTypes.ItemAmended;
        try
        {
            switch (request.Kind)
            {
                case AmendKind.Cancel:
                    if (!waste)
                    {
                        await _stock.RestoreAsync(new[] { item }, cancellationToken, order.Id);
                    }
                    else
                    {
                        // Phase 19: started food was written off without a ledger row (the Wasted figures and the slip's WasteRecorded disagreed).
                        await _stock.WritePartOffAsync(item, item.Quantity, request.Reason, order.Id, cancellationToken, wasteChoice ? StockMovementType.Waste : StockMovementType.PreparedCancelled);
                    }

                    item.CancelSent(userId, request.Reason);
                    ticket.CancelItem(itemId, now);
                    newQuantity = 0;
                    changeType = OrderChangeTypes.ItemCancelled;
                    break;
                case AmendKind.QtyReduce:
                    newQuantity = request.NewQuantity!.Value;
                    if (!waste)
                    {
                        await _stock.RestorePartAsync(item, oldQuantity - newQuantity, cancellationToken, order.Id);
                    }
                    else
                    {
                        await _stock.WritePartOffAsync(item, oldQuantity - newQuantity, request.Reason, order.Id, cancellationToken, wasteChoice ? StockMovementType.Waste : StockMovementType.PreparedCancelled);
                    }

                    item.ReduceQuantity(newQuantity);
                    ticket.ReduceItemQuantity(itemId, newQuantity);
                    break;
                case AmendKind.NoteFix:
                    item.ChangeNotes(request.NewNote);
                    newNote = item.Notes;
                    break;
                case AmendKind.ModifierFix:
                    var removed = item.RemoveModifiers(request.RemoveModifierIds!.ToHashSet());
                    if (removed.Count == 0)
                    {
                        return AppErrors.Validation("removeModifierIds", "None of those options are on this item.");
                    }

                    newNote = "Without: " + string.Join(", ", removed);
                    break;
            }
        }
        catch (HotelPOS.Domain.Common.DomainException ex)
        {
            return AppErrors.BusinessRule(ex.Message);
        }

        var slip = await _slips.AddAsync(ticket, item, request.Kind, oldQuantity, newQuantity, oldNote, newNote, request.Reason, waste, approverId, userId, cancellationToken);
        _db.Entry(order).State = EntityState.Modified;
        var table = order.Table!;
        var change = await _kitchen.RecomputeAsync(order, tickets, table, cancellationToken);
        _audit.Add(AuditActions.OrderItemAmended, nameof(Order), order.Id.ToString(),
            newValues: new
            {
                order.OrderNumber,
                ItemName = item.DisplayName,
                request.Kind,
                OldQuantity = oldQuantity,
                NewQuantity = newQuantity,
                OldNote = oldNote,
                NewNote = newNote,
                Ticket = ticket.TicketNumber,
                Slip = slip.SlipNumber,
                request.Reason,
                WasteRecorded = waste,
                ApproverId = approverId,
            });

        var result = await _orders.SaveAsync(order, cancellationToken);
        if (result.IsSuccess)
        {
            _afterCommit.Enqueue(() => _events.PublishUpdatedAsync(order, changeType));
            _afterCommit.Enqueue(() => _kitchen.PublishAsync(order, table, change, Array.Empty<KitchenOrder>(), new[] { ticket }, Array.Empty<string>()));
            _afterCommit.Enqueue(() => _slips.PublishAsync(slip, ticket, order, request.Kind));
        }

        return result;
    }
}
