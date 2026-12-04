using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Commands;

// Sent by the server's own timer (PaidSeatedReleaseService), never by a client: a paid group that has been seated for more
// than Floor.PaidSeatedReleaseMinutes is treated as departed so its chairs do not stay blocked for ever (BD-01). Returns
// how many groups were released.
public sealed record ReleasePaidSeatedGroupsCommand : ICommand<int>, IAuditedCommand;

internal sealed class ReleasePaidSeatedGroupsHandler : ICommandHandler<ReleasePaidSeatedGroupsCommand, int>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly ChairLifecycle _chairs;
    private readonly TableMerges _merges;
    private readonly TableEvents _tableEvents;

    public ReleasePaidSeatedGroupsHandler(IAppDbContext db, IClock clock, IAuditTrail audit, IAfterCommit afterCommit, ChairLifecycle chairs, TableMerges merges, TableEvents tableEvents)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
        _afterCommit = afterCommit;
        _chairs = chairs;
        _merges = merges;
        _tableEvents = tableEvents;
    }

    public async Task<Result<int>> Handle(ReleasePaidSeatedGroupsCommand command, CancellationToken cancellationToken)
    {
        var minutes = Math.Clamp(await _db.IntSettingAsync(SettingKeys.FloorPaidSeatedReleaseMinutes, 15, cancellationToken), 1, 1440);
        var cutoff = _clock.UtcNow.AddMinutes(-minutes);

        // Paid groups that still hold PaidSeated chairs, and when their last bill was settled.
        var paidIds = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && oc.Chair!.Status == ChairStatus.PaidSeated
                && (oc.Order!.Status == OrderStatus.Paid || oc.Order.Status == OrderStatus.Completed))
            .Select(oc => oc.OrderId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (paidIds.Count == 0)
        {
            return 0;
        }

        var settled = await _db.Bills.AsNoTracking()
            .Where(b => paidIds.Contains(b.OrderId) && b.Status == BillStatus.Settled)
            .GroupBy(b => b.OrderId)
            .Select(g => new { OrderId = g.Key, At = g.Max(b => b.SettledAt) })
            .ToListAsync(cancellationToken);
        var due = settled.Where(s => s.At is { } at && at <= cutoff).Select(s => s.OrderId).ToList();

        var released = 0;
        foreach (var orderId in due)
        {
            var order = await _db.Orders.Include(o => o.Table).ThenInclude(t => t!.Chairs).FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
            if (order is null)
            {
                continue;
            }

            var left = await _chairs.MarkDepartedAsync(order, order.Table, _merges, cancellationToken);
            if (left.Count == 0)
            {
                continue;
            }

            released++;
            _audit.Add(AuditActions.OrderGroupDeparted, nameof(Order), order.Id.ToString(), newValues: new
            {
                order.OrderNumber,
                Table = order.Table?.Code,
                Chairs = left.Select(c => c.Number).OrderBy(n => n).ToList(),
                Automatic = true,
                AfterMinutes = minutes,
            });
            if (order.Table is { } table)
            {
                _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table));
            }
        }

        return released;
    }
}
