using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Enums;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Reservations;

public static class ReservationOverlap
{
    public static async Task<bool> HasOverlapAsync(
        IAppDbContext db,
        int tableId,
        DateTime startUtc,
        DateTime endUtc,
        IReadOnlyCollection<int>? chairNumbers = null,
        int? excludeReservationId = null,
        CancellationToken ct = default)
    {
        var overlapping = await db.Reservations.AsNoTracking()
            .Where(r =>
                r.TableId == tableId &&
                r.Status == ReservationStatus.Booked &&
                (excludeReservationId == null || r.Id != excludeReservationId.Value) &&
                r.StartTimeUtc < endUtc &&
                r.EndTimeUtc > startUtc)
            .ToListAsync(ct);

        if (overlapping.Count == 0)
        {
            return false;
        }

        if (chairNumbers is null || chairNumbers.Count == 0)
        {
            return true;
        }

        var requested = chairNumbers.ToHashSet();
        foreach (var existing in overlapping)
        {
            var existingChairs = existing.GetChairNumbers();
            if (existingChairs.Count == 0 || existingChairs.Any(requested.Contains))
            {
                return true;
            }
        }

        return false;
    }
}
