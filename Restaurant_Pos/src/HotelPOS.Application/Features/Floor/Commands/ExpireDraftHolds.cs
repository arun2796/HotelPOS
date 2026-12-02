using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Orders;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Commands;

// Sent by the server's own timer (DraftHoldExpiryService), never by a client (BD-02, FLR-012): an unsent draft holds its chairs and
// bill letter for Floor.DraftHoldMinutes after its last change. An empty draft is cancelled; a draft with dishes keeps its order
// and its cart but gives the chairs and the letter up (sending it later takes chairs again). Returns how many drafts it settled.
public sealed record ExpireDraftHoldsCommand : ICommand<int>, IAuditedCommand;

internal sealed class ExpireDraftHoldsHandler : ICommandHandler<ExpireDraftHoldsCommand, int>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly ChairLifecycle _chairs;
    private readonly TableMerges _merges;
    private readonly TableEvents _tableEvents;
    private readonly OrderEvents _orderEvents;

    public ExpireDraftHoldsHandler(IAppDbContext db, IClock clock, IAuditTrail audit, IAfterCommit afterCommit, ChairLifecycle chairs, TableMerges merges, TableEvents tableEvents, OrderEvents orderEvents)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
        _afterCommit = afterCommit;
        _chairs = chairs;
        _merges = merges;
        _tableEvents = tableEvents;
        _orderEvents = orderEvents;
    }

    public async Task<Result<int>> Handle(ExpireDraftHoldsCommand command, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var due = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && oc.HoldExpiresAtUtc != null && oc.HoldExpiresAtUtc <= now && oc.Order!.Status == OrderStatus.Draft)
            .Select(oc => new { oc.OrderId, oc.Order!.TableId })
            .Distinct()
            .ToListAsync(cancellationToken);

        var settled = 0;
        foreach (var entry in due)
        {
            // Same order as seating: the table row first, then the order, so a waiter touching the draft right now wins or waits.
            if (entry.TableId is { } tableId)
            {
                await _db.LockTableAsync(tableId, cancellationToken);
            }

            var order = await _db.Orders
                .Include(o => o.Table)
                .Include(o => o.OrderChairs).ThenInclude(oc => oc.Chair)
                .Include(o => o.Items)
                .FirstOrDefaultAsync(o => o.Id == entry.OrderId, cancellationToken);
            if (order is null || order.Status != OrderStatus.Draft
                || !order.OrderChairs.Any(oc => oc.IsActive && oc.HoldExpiresAtUtc <= now))
            {
                continue; // sent, cancelled or touched since the first look
            }

            var table = order.Table;
            var chairNumbers = order.OrderChairs.Where(oc => oc.IsActive && oc.Chair is not null).Select(oc => oc.Chair!.Number).OrderBy(n => n).ToList();
            var billLetter = order.BillLetter;
            var tableLabel = OrderChannels.TableLabel(order.OrderType, order.OrderNumber, table?.Code);
            var cancelled = !order.ActiveItems.Any();
            if (cancelled)
            {
                order.Cancel(order.WaiterId, "Draft hold expired: nothing was ordered before the hold time ran out.", now);
            }
            else
            {
                order.SetBillLetter(null);
            }

            await _chairs.ReleaseOrderChairsAsync(order, table, cancelled && order.OpenedOnOccupiedTable, _merges, cancellationToken, ChairReleaseReason.Expired);
            _audit.Add(AuditActions.OrderDraftHoldExpired, nameof(Order), order.Id.ToString(), newValues: new
            {
                order.OrderNumber,
                Table = table?.Code,
                Chairs = chairNumbers,
                BillLetter = billLetter,
                OrderCancelled = cancelled,
                Items = order.Items.Count,
                Automatic = true,
            });
            settled++;

            if (cancelled)
            {
                _afterCommit.Enqueue(() => _orderEvents.PublishCancelledAsync(order, tableLabel));
            }

            if (table is not null)
            {
                _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table));
            }
        }

        return settled;
    }
}
