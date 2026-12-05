using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Billing;

namespace HotelPOS.Domain.Tests.Billing;

/// <summary>Phase 8: money invariants of <see cref="BillCalculator"/> over thousands of seeded random bills (portion prices, modifiers,
/// parcel packing, mixed GST rates, percentage and fixed discounts, cancelled lines, round-off on/off). The hand-written cases in
/// BillCalculatorTests pin known numbers; these prove the totals always reconcile to the paisa, whatever the mix.</summary>
public class BillCalculatorInvariantTests
{
    private static readonly decimal[] Rates = { 0m, 5m, 12m, 18m, 28m };

    private static (IReadOnlyList<BillLineInput> Lines, BillDiscountInput? Discount, bool RoundOff) RandomBill(Random random)
    {
        var count = random.Next(1, 9);
        var lines = new List<BillLineInput>();
        for (var i = 1; i <= count; i++)
        {
            var parcel = random.Next(4) == 0;
            lines.Add(new BillLineInput(
                i, "Item " + i, random.Next(1, 12),
                Math.Round((decimal)(random.NextDouble() * 900) + 1m, 2),
                random.Next(3) == 0 ? Math.Round((decimal)(random.NextDouble() * 40), 2) : 0m,
                Rates[random.Next(Rates.Length)],
                IsCancelled: random.Next(10) == 0,
                IsParcel: parcel,
                PackagingCharge: parcel ? random.Next(0, 4) * 5m : 0m));
        }

        BillDiscountInput? discount = random.Next(3) switch
        {
            0 => null,
            1 => new BillDiscountInput(DiscountType.Percentage, Math.Round((decimal)(random.NextDouble() * 100), 2)),
            _ => new BillDiscountInput(DiscountType.FixedAmount, Math.Round((decimal)(random.NextDouble() * 3000), 2)),
        };
        return (lines, discount, random.Next(2) == 0);
    }

    [Fact]
    public void RandomBills_AlwaysReconcile_ToThePaisa()
    {
        var random = new Random(20261201);
        for (var run = 0; run < 5000; run++)
        {
            var (lines, discount, roundOff) = RandomBill(random);
            var live = lines.Where(l => !l.IsCancelled).ToList();
            if (live.Count == 0)
            {
                continue; // a bill without active items is rejected before it reaches the calculator
            }

            var r = BillCalculator.Calculate(lines, discount, roundOff);
            var because = $"run {run}, discount {discount?.Type} {discount?.Value}, roundOff {roundOff}, {live.Count} live lines";

            r.Lines.Should().HaveCount(live.Count, because);
            r.Subtotal.Should().Be(r.Lines.Sum(l => l.LineSubtotal), because);
            r.DiscountAmount.Should().Be(r.Lines.Sum(l => l.DiscountShare), $"the per-line shares add up to the discount exactly; {because}");
            r.TaxableAmount.Should().Be(r.Subtotal - r.DiscountAmount, because);
            r.TaxAmount.Should().Be(r.Lines.Sum(l => l.TaxAmount), because);
            r.TaxGroups.Sum(g => g.TaxAmount).Should().Be(r.TaxAmount, $"grouping by rate loses nothing; {because}");
            r.Lines.Sum(l => l.LineTotal).Should().Be(r.TaxableAmount + r.TaxAmount, because);
            r.GrandTotal.Should().Be(r.TaxableAmount + r.TaxAmount + r.RoundOff, because);

            r.DiscountAmount.Should().BeInRange(0m, r.Subtotal, "a discount never exceeds the subtotal; " + because);
            r.Lines.Should().OnlyContain(l => l.DiscountShare >= 0m && l.DiscountShare <= l.LineSubtotal, because);
            r.Lines.Should().OnlyContain(l => l.TaxableAmount >= 0m && l.TaxAmount >= 0m && l.LineTotal >= 0m, because);
            r.GrandTotal.Should().BeGreaterThanOrEqualTo(0m, because);

            if (roundOff)
            {
                Math.Abs(r.RoundOff).Should().BeLessThanOrEqualTo(0.50m, because);
                (r.GrandTotal % 1m).Should().Be(0m, $"round-off lands on a whole rupee; {because}");
            }
            else
            {
                r.RoundOff.Should().Be(0m, because);
            }

            // Every amount is held to two decimals: nothing a printed bill or a payment could disagree with.
            foreach (var value in new[] { r.Subtotal, r.DiscountAmount, r.TaxableAmount, r.TaxAmount, r.RoundOff, r.GrandTotal }.Concat(r.Lines.SelectMany(l => new[] { l.LineSubtotal, l.DiscountShare, l.TaxableAmount, l.TaxAmount, l.LineTotal })))
            {
                value.Should().Be(Math.Round(value, 2, MidpointRounding.AwayFromZero), because);
            }
        }
    }

    [Fact]
    public void TheLineAmount_IsQuantityTimesUnitPricePlusModifiers_AndThePackingChargeIsNeverAddedTwice()
    {
        var random = new Random(7);
        for (var run = 0; run < 2000; run++)
        {
            var quantity = random.Next(1, 10);
            var price = Math.Round((decimal)(random.NextDouble() * 500) + 1m, 2);
            var modifiers = Math.Round((decimal)(random.NextDouble() * 30), 2);
            var packing = random.Next(0, 4) * 5m;
            var rate = Rates[random.Next(Rates.Length)];
            var line = new BillLineInput(1, "x", quantity, price, modifiers, rate, IsParcel: true, PackagingCharge: packing);

            var r = BillCalculator.Calculate(new[] { line }, null, roundOff: false);

            // An older (pre-Phase 50) line: UnitPrice already contains the packing (the order froze "180 + 10 packing" into the unit price); PackagingCharge on the
            // input is a record of it, not an extra. Per-line packing (PackagingPerLine) is covered by ParcelChargePerLineTests.
            var expected = BillCalculator.Money(quantity * (price + modifiers));
            r.Subtotal.Should().Be(expected, $"qty {quantity} x ({price} + {modifiers}), packing {packing} already inside the price");
            r.TaxAmount.Should().Be(BillCalculator.Money(expected * rate / 100m), $"GST {rate}% on the whole line amount");
        }
    }

    [Fact]
    public void ADiscount_NeverChangesTheOrderOfMagnitude_AndAFullDiscountLeavesNoTax()
    {
        var lines = new[]
        {
            new BillLineInput(1, "a", 3, 99.99m, 0m, 18m),
            new BillLineInput(2, "b", 1, 0.01m, 0m, 5m),
        };

        var r = BillCalculator.Calculate(lines, new BillDiscountInput(DiscountType.Percentage, 100m), roundOff: true);

        r.TaxableAmount.Should().Be(0m);
        r.TaxAmount.Should().Be(0m);
        r.GrandTotal.Should().Be(0m);
    }
}
