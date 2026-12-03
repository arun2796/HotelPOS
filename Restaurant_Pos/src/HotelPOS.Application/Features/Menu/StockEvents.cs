using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Realtime;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Menu;

// Live stock (Phase 11): after a count or switch changes, the new state of just those dishes goes out as StockChanged, queued
// before the MenuChanged event of the same menu version so that clients which patch in place can skip the reload.
internal static class StockEvents
{
    public static async Task<IReadOnlyList<StockLevelDto>> ReadAsync(IAppDbContext db, IReadOnlyCollection<int> ids, CancellationToken cancellationToken) =>
        await db.MenuItems.AsNoTracking().Where(m => ids.Contains(m.Id))
            .Select(m => new StockLevelDto
            {
                MenuItemId = m.Id,
                StockMode = m.StockMode,
                StockRemaining = m.StockRemaining,
                IsAvailable = m.IsAvailable,
                ManuallyUnavailable = m.ManuallyUnavailable,
            })
            .ToListAsync(cancellationToken);

    public static void Enqueue(IAfterCommit afterCommit, IRealtimeNotifier realtime, IClock clock, int version, IReadOnlyList<StockLevelDto> levels)
    {
        if (levels.Count == 0)
        {
            return;
        }

        afterCommit.Enqueue(() => realtime.PublishAsync(HubEvents.StockChanged, new StockChangedEvent
        {
            OccurredAtUtc = clock.UtcNow,
            MenuVersion = version,
            EntityVersion = version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Levels = levels,
        }, RealtimeAudience.All, CancellationToken.None));
    }
}
