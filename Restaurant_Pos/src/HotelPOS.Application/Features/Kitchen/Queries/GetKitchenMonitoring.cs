using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Kitchen.Queries;

// Phase 49 (KIT-007/008): the manager's monitoring read. Counts per station of what is cooking and what is waiting, today's throughput
// and recalls, and the list of cooked food nobody has collected. Read-only; the live events keep a screen current between reads.
public sealed record GetKitchenMonitoringQuery : IQuery<KitchenMonitoringDto>, IRequirePermission
{
    public string Permission => Permissions.ReportsView;
}

internal sealed class GetKitchenMonitoringHandler : IQueryHandler<GetKitchenMonitoringQuery, KitchenMonitoringDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;

    public GetKitchenMonitoringHandler(IAppDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<KitchenMonitoringDto>> Handle(GetKitchenMonitoringQuery request, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var (from, to) = await _db.BusinessDayAsync(_clock, null, cancellationToken);
        var delayMinutes = await _db.IntSettingAsync(SettingKeys.KitchenDelayMinutes, 15, cancellationToken);
        var reminderMinutes = await _db.IntSettingAsync(SettingKeys.KitchenPickupReminderMinutes, 5, cancellationToken);
        var stations = await _db.PreparationStations.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).ThenBy(s => s.Name).ToListAsync(cancellationToken);

        var live = await _db.KitchenOrders.AsNoTracking()
            .Where(k => k.Status == KitchenOrderStatus.New || k.Status == KitchenOrderStatus.Accepted
                || k.Status == KitchenOrderStatus.Preparing || k.Status == KitchenOrderStatus.Ready)
            .Select(k => new
            {
                k.Id,
                k.TicketNumber,
                k.PreparationStationId,
                k.Status,
                k.CreatedAt,
                k.ReadyAt,
                TableLabel = k.TableLabelAtCreate,
                OrderNumber = k.Order!.OrderNumber,
                k.Order.OrderType,
                TableCode = k.Order.Table == null ? null : k.Order.Table.Code,
                WaiterId = k.Order.WaiterId,
            })
            .ToListAsync(cancellationToken);
        var today = await _db.KitchenOrders.AsNoTracking()
            .Where(k => (k.Status == KitchenOrderStatus.Completed && k.CompletedAt >= from && k.CompletedAt < to)
                || (k.LastRecalledAt >= from && k.LastRecalledAt < to)
                || (k.StartedAt != null && k.ReadyAt != null && k.ReadyAt >= from && k.ReadyAt < to))
            .Select(k => new { k.PreparationStationId, k.Status, k.PickupKind, k.CompletedAt, k.LastRecalledAt, k.StartedAt, k.ReadyAt })
            .ToListAsync(cancellationToken);
        var slips = await _db.KitchenVoidTickets.AsNoTracking()
            .Where(v => v.CreatedAt >= from && v.CreatedAt < to)
            .GroupBy(v => v.PreparationStationId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        var overrides = stations.Where(s => s.PickupReminderMinutes != null).ToDictionary(s => s.Id, s => s.PickupReminderMinutes!.Value);
        int Reminder(int stationId) => overrides.TryGetValue(stationId, out var own) ? own : reminderMinutes;

        var rows = new List<KitchenStationMonitorDto>();
        foreach (var station in stations)
        {
            var mine = live.Where(k => k.PreparationStationId == station.Id).ToList();
            var ready = mine.Where(k => k.Status == KitchenOrderStatus.Ready).ToList();
            var cooking = mine.Where(k => k.Status != KitchenOrderStatus.Ready).ToList();
            var threshold = Reminder(station.Id);
            var done = today.Where(k => k.PreparationStationId == station.Id).ToList();
            var prep = done.Where(k => k.StartedAt != null && k.ReadyAt != null && k.ReadyAt >= from && k.ReadyAt < to)
                .Select(k => (int)Math.Max(0, (k.ReadyAt!.Value - k.StartedAt!.Value).TotalSeconds)).ToList();
            rows.Add(new KitchenStationMonitorDto
            {
                StationId = station.Id,
                StationCode = station.Code,
                StationName = station.Name,
                New = mine.Count(k => k.Status == KitchenOrderStatus.New),
                Accepted = mine.Count(k => k.Status == KitchenOrderStatus.Accepted),
                Preparing = mine.Count(k => k.Status == KitchenOrderStatus.Preparing),
                Ready = ready.Count,
                Delayed = delayMinutes > 0 ? cooking.Count(k => (now - k.CreatedAt).TotalMinutes >= delayMinutes) : 0,
                Uncollected = threshold > 0 ? ready.Count(k => k.ReadyAt != null && (now - k.ReadyAt.Value).TotalMinutes >= threshold) : 0,
                OldestReadyWaitingMinutes = ready.Count == 0 ? 0 : (int)ready.Where(k => k.ReadyAt != null).Select(k => (now - k.ReadyAt!.Value).TotalMinutes).DefaultIfEmpty(0).Max(),
                CompletedToday = done.Count(k => k.Status == KitchenOrderStatus.Completed && k.CompletedAt >= from && k.CompletedAt < to),
                HandedOverToday = done.Count(k => k.Status == KitchenOrderStatus.Completed && k.PickupKind == PickupKind.CounterHandover && k.CompletedAt >= from && k.CompletedAt < to),
                RecalledToday = done.Count(k => k.LastRecalledAt >= from && k.LastRecalledAt < to),
                AmendmentSlipsToday = slips.GetValueOrDefault(station.Id),
                AveragePrepSecondsToday = prep.Count == 0 ? null : (int)prep.Average(),
            });
        }

        var codes = stations.ToDictionary(s => s.Id, s => s.Code);
        var waiterIds = live.Select(k => k.WaiterId).Distinct().ToList();
        var waiters = await _db.Users.AsNoTracking().Where(u => waiterIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        var uncollected = live
            .Where(k => k.Status == KitchenOrderStatus.Ready && k.ReadyAt != null && Reminder(k.PreparationStationId) is var threshold && threshold > 0
                && (now - k.ReadyAt.Value).TotalMinutes >= threshold)
            .OrderBy(k => k.ReadyAt)
            .Take(50)
            .Select(k => new KitchenUncollectedDto
            {
                TicketId = k.Id,
                TicketNumber = k.TicketNumber,
                TableCode = k.TableLabel ?? OrderChannels.TableLabel(k.OrderType, k.OrderNumber, k.TableCode),
                StationCode = codes.GetValueOrDefault(k.PreparationStationId, string.Empty),
                WaiterName = waiters.GetValueOrDefault(k.WaiterId, string.Empty),
                OrderType = k.OrderType,
                WaitingMinutes = (int)(now - k.ReadyAt!.Value).TotalMinutes,
            })
            .ToList();

        return new KitchenMonitoringDto
        {
            ServerTimeUtc = now,
            DelayMinutes = delayMinutes,
            PickupReminderMinutes = reminderMinutes,
            Stations = rows,
            Uncollected = uncollected,
        };
    }
}
