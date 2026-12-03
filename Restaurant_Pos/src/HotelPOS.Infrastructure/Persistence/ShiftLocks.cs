using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Enums;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Infrastructure.Persistence;

public sealed class ShiftLocks : IShiftLocks
{
    private readonly AppDbContext _db;

    public ShiftLocks(AppDbContext db)
    {
        _db = db;
    }

    public async Task<bool> LockForUpdateAsync(int shiftId, CancellationToken cancellationToken = default)
    {
        var ids = await _db.Database
            .SqlQuery<int>($"SELECT \"Id\" AS \"Value\" FROM \"CashShifts\" WHERE \"Id\" = {shiftId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return ids.Count > 0;
    }

    // FOR SHARE, not the KEY SHARE the payment's foreign key takes: it must conflict with the close's update.
    public async Task<int?> LockOpenShiftOfDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var ids = await _db.Database
            .SqlQuery<int>($"SELECT \"Id\" AS \"Value\" FROM \"CashShifts\" WHERE \"DeviceId\" = {deviceId} AND \"Status\" = {(int)CashShiftStatus.Open} FOR SHARE")
            .ToListAsync(cancellationToken);
        return ids.Count == 0 ? null : ids[0];
    }

    public async Task<IReadOnlyList<LockedShift>> LockOpenShiftsOfDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var rows = await _db.Database
            .SqlQuery<LockedShiftRow>($"SELECT \"Id\", \"CashierUserId\" FROM \"CashShifts\" WHERE \"DeviceId\" = {deviceId} AND \"Status\" = {(int)CashShiftStatus.Open} ORDER BY \"Id\" FOR SHARE")
            .ToListAsync(cancellationToken);
        return rows.Select(r => new LockedShift(r.Id, r.CashierUserId)).ToList();
    }

    private sealed class LockedShiftRow
    {
        public int Id { get; set; }

        public int CashierUserId { get; set; }
    }
}
