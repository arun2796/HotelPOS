using System.Reflection;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Tests.Billing;

// Phase 50: a parcel's packing charge is paid ONCE per line, whatever the quantity (Idli x4 parcel = 4 x 40 + 5, not 4 x 45).
// Lines written before Phase 50 (PackagingPerLine = false) keep the packing inside UnitPrice, so their totals never change.
public class ParcelChargePerLineTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(1, 45)]
    [InlineData(2, 85)]
    [InlineData(4, 165)]
    [InlineData(5, 205)]
    public void APerLineParcel_PaysThePackingOnce_WhateverTheQuantity(int quantity, decimal expected)
    {
        var line = new BillLineInput(1, "Idli (Parcel)", quantity, 40m, 0m, 0m, IsParcel: true, PackagingCharge: 5m, PackagingPerLine: true);

        var result = BillCalculator.Calculate(new[] { line }, null, roundOff: false);

        result.Subtotal.Should().Be(expected);
        result.GrandTotal.Should().Be(expected);
    }

    [Fact]
    public void GstIsTakenOnTheWholeLine_PackingIncluded()
    {
        var line = new BillLineInput(1, "Idli (Parcel)", 2, 40m, 0m, 5m, IsParcel: true, PackagingCharge: 5m, PackagingPerLine: true);

        var result = BillCalculator.Calculate(new[] { line }, null, roundOff: false);

        result.TaxableAmount.Should().Be(85m);
        result.TaxAmount.Should().Be(4.25m);
    }

    [Fact]
    public void AnOlderLine_KeepsThePackingInsideTheUnitPrice()
    {
        // Before Phase 50 the order froze "40 + 5 packing" into a unit price of 45.
        var line = new BillLineInput(1, "Idli (Parcel)", 2, 45m, 0m, 0m, IsParcel: true, PackagingCharge: 5m);

        BillCalculator.Calculate(new[] { line }, null, roundOff: false).Subtotal.Should().Be(90m);
    }

    [Fact]
    public void TheOrderLine_AddsThePackingOnce_AndReportsItAsTheParcelCharge()
    {
        var perLine = Item(unitPrice: 40m, quantity: 4, packagingPerLine: true);
        var older = Item(unitPrice: 45m, quantity: 4, packagingPerLine: false);

        perLine.LineTotal.Should().Be(165m);
        perLine.ParcelChargeTotal.Should().Be(5m);
        older.LineTotal.Should().Be(180m, "an older line is never re-priced");
        older.ParcelChargeTotal.Should().Be(20m);
    }

    [Fact]
    public void SplittingAPerLineParcelByQuantity_NeverChargesThePackingTwice()
    {
        var order = new Order(new Table("T05", null, 1, 4), waiterId: 3, guestCount: 2, notes: null);
        order.ReplaceDraftItems(new[] { Item(40m, 4, packagingPerLine: true) });
        order.Submit(Now);
        var bill = new Bill(order, "T05", new[]
        {
            new BillLineInput(1, "Idli (Parcel)", 4, 40m, 0m, 0m, IsParcel: true, PackagingCharge: 5m, PackagingPerLine: true),
            new BillLineInput(2, "Tea", 1, 20m, 0m, 0m),
        }, roundOff: false);
        var id = 1;
        foreach (var item in bill.Items)
        {
            typeof(BillItem).GetProperty(nameof(BillItem.Id), BindingFlags.Instance | BindingFlags.Public)!.SetValue(item, id++);
        }

        bill.GrandTotal.Should().Be(185m);
        var idli = bill.Items.Single(i => i.OrderItemId == 1);

        var sibling = bill.SplitOff(new[] { (idli.Id, (int?)2) }, 1, false);

        var moved = sibling.Items.Should().ContainSingle().Subject;
        moved.IsParcel.Should().BeTrue();
        moved.LinePackaging.Should().Be(0m, "the packing stays on the line it was charged on");
        idli.LinePackaging.Should().Be(5m);
        (bill.GrandTotal + sibling.GrandTotal).Should().Be(185m);
    }

    private static OrderItem Item(decimal unitPrice, int quantity, bool packagingPerLine) =>
        new(1, "Idli (Parcel)", unitPrice, quantity, null, null, 0m, 1, Array.Empty<OrderItemModifier>(),
            isParcel: true, packagingCharge: 5m, packagingPerLine: packagingPerLine);
}
