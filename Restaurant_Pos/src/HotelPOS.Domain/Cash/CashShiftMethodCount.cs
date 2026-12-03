namespace HotelPOS.Domain.Cash;

// What the cashier counted for one non-cash payment method at close, against what the system expected (PAY-005).
public sealed class CashShiftMethodCount
{
    private CashShiftMethodCount()
    {
    }

    public CashShiftMethodCount(int shiftId, int paymentMethodId, decimal expected, decimal counted)
    {
        ShiftId = shiftId;
        PaymentMethodId = paymentMethodId;
        Expected = expected;
        Counted = counted;
    }

    public int Id { get; private set; }
    public int ShiftId { get; private set; }
    public int PaymentMethodId { get; private set; }
    public decimal Expected { get; private set; }
    public decimal Counted { get; private set; }

    public decimal Variance => Counted - Expected;
}
