using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Kitchen.Commands;

// KIT-008 / KT4: cooked food waiting at the pass longer than Kitchen.PickupReminderMinutes re-pings the order's waiter and the
// managers (KitchenTicketUncollected), then again every interval until someone picks it up or it is recalled. 0 switches it off. A station
// may carry its own interval (PreparationStation.PickupReminderMinutes), so a slow pass can wait longer than a counter.
// Run once a minute by the API host. Returns how many tickets were announced.
public sealed record NotifyUncollectedTicketsCommand : ICommand<int>;

internal sealed class NotifyUncollectedTicketsHandler : ICommandHandler<NotifyUncollectedTicketsCommand, int>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAfterCommit _afterCommit;
    private readonly IRealtimeNotifier _realtime;
    private readonly IAuditTrail _audit;

    public NotifyUncollectedTicketsHandler(IAppDbContext db, IClock clock, IAfterCommit afterCommit, IRealtimeNotifier realtime, IAuditTrail audit)
    {
        _db = db;
        _clock = clock;
        _afterCommit = afterCommit;
        _realtime = realtime;
        _audit = audit;
    }

    public async Task<Result<int>> Handle(NotifyUncollectedTicketsCommand command, CancellationToken cancellationToken)
    {
        var minutes = await _db.IntSettingAsync(SettingKeys.KitchenPickupReminderMinutes, 5, cancellationToken);
        // Phase 49 (KIT-008): each station may override the interval (PreparationStation.PickupReminderMinutes: 0 = off, null = the setting).
        var overrides = await _db.PreparationStations.AsNoTracking()
            .Where(s => s.PickupReminderMinutes != null)
            .ToDictionaryAsync(s => s.Id, s => s.PickupReminderMinutes!.Value, cancellationToken);
        int Effective(int stationId) => overrides.TryGetValue(stationId, out var own) ? own : minutes;
        var positive = overrides.Values.Where(v => v > 0).Append(minutes).Where(v => v > 0).ToList();
        if (positive.Count == 0)
        {
            return 0;
        }

        var now = _clock.UtcNow;
        var dueBefore = now.AddMinutes(-positive.Min());
        var candidates = await _db.KitchenOrders
            .Include(k => k.Order).ThenInclude(o => o!.Table)
            .Where(k => k.Status == KitchenOrderStatus.Ready
                && k.ReadyAt != null && k.ReadyAt <= dueBefore
                && (k.UncollectedNotifiedAt == null || k.UncollectedNotifiedAt <= dueBefore))
            .OrderBy(k => k.ReadyAt)
            .Take(300)
            .ToListAsync(cancellationToken);
        var tickets = candidates
            .Where(k => Effective(k.PreparationStationId) is var own && own > 0
                && k.ReadyAt <= now.AddMinutes(-own) && (k.UncollectedNotifiedAt == null || k.UncollectedNotifiedAt <= now.AddMinutes(-own)))
            .Take(100)
            .ToList();
        if (tickets.Count == 0)
        {
            return 0;
        }

        foreach (var ticket in tickets)
        {
            var first = ticket.UncollectedNotifiedAt is null;
            ticket.MarkUncollectedNotified(now);
            if (first)
            {
                _audit.Add(AuditActions.KitchenTicketUncollected, "KitchenTicket", ticket.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    newValues: new { ticket.TicketNumber, Order = ticket.Order!.OrderNumber, WaitingMinutes = (int)(now - ticket.ReadyAt!.Value).TotalMinutes });
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        foreach (var ticket in tickets)
        {
            var order = ticket.Order!;
            var evt = new KitchenTicketUncollectedEvent
            {
                OccurredAtUtc = now,
                EntityId = ticket.Id,
                EntityVersion = RowVersions.Encode(ticket.RowVersion),
                TicketId = ticket.Id,
                TicketNumber = ticket.TicketNumber,
                OrderId = order.Id,
                OrderNumber = order.OrderNumber,
                TableCode = ticket.TableLabelAtCreate ?? OrderChannels.TableLabel(order.OrderType, order.OrderNumber, order.Table?.Code),
                StationId = ticket.PreparationStationId,
                WaiterId = order.WaiterId,
                WaitingMinutes = (int)(now - ticket.ReadyAt!.Value).TotalMinutes,
            };

            // The waiter and the managers (and the pass, so the KDS can flash the card). Takeaway/delivery food also reaches the
            // cashiers, who hand it over at the counter (BD-05).
            var roles = order.OrderType == OrderType.DineIn
                ? new[] { Roles.Manager, Roles.Kitchen }
                : new[] { Roles.Manager, Roles.Kitchen, Roles.Cashier };
            var audience = new RealtimeAudience { StationIds = new[] { ticket.PreparationStationId }, Roles = roles, UserIds = new[] { order.WaiterId } };
            _afterCommit.Enqueue(() => _realtime.PublishAsync(HubEvents.KitchenTicketUncollected, evt, audience, CancellationToken.None));
        }

        return tickets.Count;
    }
}
