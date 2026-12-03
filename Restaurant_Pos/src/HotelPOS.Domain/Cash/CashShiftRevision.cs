namespace HotelPOS.Domain.Cash;

// The closing (Z) figures of a shift that was reopened, kept so the first count is not lost (SHF-004, SHF-007).
// Revision 1 is the first close, 2 the second, and so on.
public sealed class CashShiftRevision
{
    private CashShiftRevision()
    {
    }

    public CashShiftRevision(int shiftId, int revision, string snapshotJson, string reason, int? approvedBy, DateTime atUtc)
    {
        ShiftId = shiftId;
        Revision = revision;
        SnapshotJson = snapshotJson;
        Reason = reason;
        ApprovedBy = approvedBy;
        At = atUtc;
    }

    public int Id { get; private set; }
    public int ShiftId { get; private set; }
    public int Revision { get; private set; }
    public string SnapshotJson { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;
    public int? ApprovedBy { get; private set; }
    public DateTime At { get; private set; }
}
