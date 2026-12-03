using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Cash;

// A shortage (negative) or excess (positive) posted when a shift is counted with a variance (SHF-007, BD-25). A reopen posts
// the opposite amount, so the sum of a shift's adjustments is always the variance of its current count.
public sealed class CashAdjustment : BaseEntity
{
    private CashAdjustment()
    {
    }

    public CashAdjustment(int shiftId, decimal amount, string reason, int? approvedBy, DateTime atUtc)
    {
        ShiftId = shiftId;
        Amount = amount;
        Reason = reason;
        ApprovedBy = approvedBy;
        At = atUtc;
    }

    public int ShiftId { get; private set; }

    // Counted minus expected: negative is a shortage.
    public decimal Amount { get; private set; }

    public string Reason { get; private set; } = string.Empty;
    public int? ApprovedBy { get; private set; }
    public DateTime At { get; private set; }
}
