using HotelPOS.Desktop.Modules.Billing;
using static HotelPOS.Desktop.Modules.Billing.CashierWorkspaceView;

namespace HotelPOS.Desktop.Tests;

/// <summary>The cashier's three panes must fit the page width of every supported window (1024x768 terminals included).</summary>
public class CashierWorkspaceLayoutTests
{
    [Theory]
    [InlineData(1500, PaneTier.Wide)]
    [InlineData(1200, PaneTier.Wide)]
    [InlineData(1199, PaneTier.Narrow)]
    [InlineData(1080, PaneTier.Narrow)]
    [InlineData(1079, PaneTier.Medium)]
    [InlineData(920, PaneTier.Medium)]
    [InlineData(919, PaneTier.Compact)]
    [InlineData(780, PaneTier.Compact)]
    public void TierFor_PicksThePaneTierForThePageWidth(double width, PaneTier expected) =>
        TierFor(width).Should().Be(expected);

    [Theory]
    [InlineData(1200)]
    [InlineData(1079)]
    [InlineData(919)]
    [InlineData(768)]
    public void ThePanesFit_AtTheSmallestWidthOfEveryTier(double width) =>
        SizesFor(TierFor(width)).RequiredWidth.Should().BeLessThanOrEqualTo(Math.Max(width, 768));

    // fa/desk: master–detail below 1104 DIP gives the bill + payment the page; a short page moves the tax breakdown into the scrolling lines.
    [Theory]
    [InlineData(0, false)]
    [InlineData(420, true)]
    [InlineData(599, true)]
    [InlineData(600, false)]
    [InlineData(900, false)]
    public void IsShort_BelowSixHundredDip(double height, bool expected) => IsShort(height).Should().Be(expected);

    [Theory]
    [InlineData(892, 300)]
    [InlineData(999, 300)]
    [InlineData(1000, 330)]
    [InlineData(1103, 330)]
    public void MasterDetail_PaymentColumn_LeavesTheBillAtLeastHalfThePage(double width, double pay)
    {
        StackedPayWidthFor(width).Should().Be(pay);
        (width - 32 - 12 - pay).Should().BeGreaterThan(width / 2);
    }

    [Theory]
    [InlineData(true, "CASH", "Cash", "cash")]
    [InlineData(false, "CARD", "Card", "card")]
    [InlineData(false, "DC", "Debit card", "card")]
    [InlineData(false, "UPI", "UPI", "upi")]
    [InlineData(false, "GPAY", "GPay QR", "upi")]
    [InlineData(false, "WALLET", "Paytm wallet", "wallet")]
    [InlineData(false, "CREDIT", "Credit (house account)", "card")]
    public void PaymentMethodTiles_PickAnIcon(bool isCash, string code, string name, string icon) =>
        PaymentMethodButton.IconFor(new HotelPOS.Contracts.Billing.PaymentMethodDto { IsCash = isCash, Code = code, Name = name }).Should().Be(icon);

    [Theory]
    [InlineData(HotelPOS.Contracts.Enums.OrderType.DineIn, "T06", null, "#1009 · T06", "Dine In · Arun (Waiter)")]
    [InlineData(HotelPOS.Contracts.Enums.OrderType.DineIn, "T06", "B", "#1009 · T06 B", "Dine In · Arun (Waiter)")]
    [InlineData(HotelPOS.Contracts.Enums.OrderType.Takeaway, "TA-1009", null, "#1009", "Takeaway · Arun (Waiter)")]
    [InlineData(HotelPOS.Contracts.Enums.OrderType.Delivery, "", null, "#1009", "Delivery · Arun (Waiter)")]
    public void QueueCard_ShowsIdentityAndChannel(HotelPOS.Contracts.Enums.OrderType type, string table, string? letter, string identity, string subtitle)
    {
        var item = new BillQueueItemViewModel(new HotelPOS.Contracts.Billing.BillSummaryDto
        {
            OrderNumber = 1009, TableCode = table, BillLetter = letter, OrderType = type, WaiterName = "Arun (Waiter)", RequestedAtUtc = DateTime.UtcNow,
        }, "COUNTER-1");
        item.IdentityText.Should().Be(identity);
        item.SubtitleText.Should().Be(subtitle);
        item.TimeText.Should().NotBeEmpty();
    }
}
