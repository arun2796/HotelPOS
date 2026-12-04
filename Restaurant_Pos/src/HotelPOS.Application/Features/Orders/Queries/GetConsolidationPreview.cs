using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Queries;

// What combining would do, read-only (MT7): the lines and tickets that would move, the guests and amount afterwards, and what the
// caller should know before confirming. The same ownership and state rules as the command: an order the caller may not change is an
// error; one that cannot be combined (a draft, billed or paid) answers CanConsolidate = false with the reason.
public sealed record GetConsolidationPreviewQuery(int TargetOrderId, IReadOnlyList<int> SourceOrderIds)
    : IQuery<ConsolidationPreviewDto>, IRequirePermission
{
    public string Permission => Permissions.OrdersCreate;
}

internal sealed class GetConsolidationPreviewHandler : IQueryHandler<GetConsolidationPreviewQuery, ConsolidationPreviewDto>
{
    private readonly IAppDbContext _db;
    private readonly OrderSteps _orders;
    private readonly KitchenSync _kitchen;

    public GetConsolidationPreviewHandler(IAppDbContext db, OrderSteps orders, KitchenSync kitchen)
    {
        _db = db;
        _orders = orders;
        _kitchen = kitchen;
    }

    public async Task<Result<ConsolidationPreviewDto>> Handle(GetConsolidationPreviewQuery request, CancellationToken cancellationToken)
    {
        var sourceIds = request.SourceOrderIds.Distinct().ToList();
        if (sourceIds.Count == 0 || sourceIds.Contains(request.TargetOrderId))
        {
            return AppErrors.Validation("sourceOrderIds", "Choose at least one other order to combine into this one.");
        }

        var (target, targetError) = await _orders.LoadForChangeAsync(request.TargetOrderId, cancellationToken);
        if (targetError is not null)
        {
            return targetError;
        }

        var sources = new List<HotelPOS.Domain.Orders.Order>();
        foreach (var id in sourceIds)
        {
            var (loaded, error) = await _orders.LoadForChangeAsync(id, cancellationToken);
            if (error is not null)
            {
                return error;
            }

            sources.Add(loaded!);
        }

        var blocked = ConsolidationRules.StateError(target!, sources)?.Message;
        var involvedIds = sources.Select(s => s.Id).Append(target!.Id).ToList();
        if (blocked is null && await _db.Bills.AnyAsync(b => involvedIds.Contains(b.OrderId) && b.Payments.Any(), cancellationToken))
        {
            blocked = "An order that has a payment cannot be combined with another one.";
        }

        var sourceDtos = new List<ConsolidationSourceDto>();
        var tickets = new List<ConsolidationTicketDto>();
        var warnings = new List<string>();
        var targetWaiter = await _orders.WaiterNameAsync(target.WaiterId, cancellationToken);
        foreach (var source in sources)
        {
            var waiter = await _orders.WaiterNameAsync(source.WaiterId, cancellationToken);
            var tableCode = OrderChannels.TableLabel(source.OrderType, source.OrderNumber, source.Table?.Code);
            sourceDtos.Add(new ConsolidationSourceDto
            {
                OrderId = source.Id,
                OrderNumber = source.OrderNumber,
                TableCode = tableCode,
                BillLetter = source.BillLetter,
                WaiterName = waiter,
                Status = source.Status,
                GuestCount = source.GuestCount,
                ItemCount = source.ActiveItems.Count(),
                ApproxSubtotal = source.ApproxSubtotal,
            });

            foreach (var ticket in (await _kitchen.LoadTicketsAsync(source.Id, cancellationToken)).Where(k => k.Status != KitchenOrderStatus.Cancelled))
            {
                tickets.Add(new ConsolidationTicketDto { TicketId = ticket.Id, TicketNumber = ticket.TicketNumber, FromOrderId = source.Id, Status = ticket.Status });
            }

            if (source.Table is { } sourceTable && sourceTable.Id != target.TableId)
            {
                warnings.Add($"Table {sourceTable.Code} is freed once its order is combined.");
            }

            if (source.WaiterId != target.WaiterId)
            {
                warnings.Add($"Order #{source.OrderNumber} was taken by {waiter}; it joins the order of {targetWaiter}.");
            }
        }

        var cooking = tickets.Count(t => t.Status is KitchenOrderStatus.Preparing or KitchenOrderStatus.Accepted or KitchenOrderStatus.Ready);
        if (cooking > 0)
        {
            warnings.Add($"{cooking} kitchen ticket{(cooking == 1 ? " is" : "s are")} already being prepared; they stay on the kitchen screen with the same number.");
        }

        var openBills = await _db.Bills.CountAsync(b => b.OrderId == target.Id && b.Status == BillStatus.Open, cancellationToken);
        if (openBills > 0)
        {
            warnings.Add("The open bill of the target order will include the dishes that move.");
        }

        return new ConsolidationPreviewDto
        {
            TargetOrderId = target.Id,
            TargetOrderNumber = target.OrderNumber,
            TargetTableCode = OrderChannels.TableLabel(target.OrderType, target.OrderNumber, target.Table?.Code),
            Sources = sourceDtos,
            LinesMoved = sourceDtos.Sum(s => s.ItemCount),
            QuantityMoved = sources.Sum(s => s.ActiveItems.Sum(i => i.Quantity)),
            Tickets = tickets,
            OpenBillsAffected = openBills,
            GuestsAfter = target.GuestCount + sources.Sum(s => s.GuestCount),
            ApproxSubtotalAfter = target.ApproxSubtotal + sources.Sum(s => s.ApproxSubtotal),
            Warnings = warnings,
            CanConsolidate = blocked is null,
            BlockedReason = blocked,
            RowVersions = sources.Append(target).ToDictionary(o => o.Id, o => RowVersions.Encode(o.RowVersion)),
        };
    }
}
