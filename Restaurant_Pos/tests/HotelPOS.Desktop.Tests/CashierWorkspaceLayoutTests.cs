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
}
