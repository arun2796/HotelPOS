using FluentAssertions;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Desktop.Converters;
using HotelPOS.Desktop.Modules.Common;
using Xunit;

namespace HotelPOS.Desktop.Tests;

/// <summary>
/// Owner palette 2026-12-05: bill requested, awaiting payment, unpaid and partially paid are purple and Paid is green on the
/// desktop exactly as on Android (WebTokenContractTests pins the web side to the same tokens). Covers StatusBadge (tone keys),
/// StatusChip / donut / legend (accent keys) and the floor-map tiles (DesignSystem.xaml), which used to paint Billing lime.
/// </summary>
public sealed class BillingToneTests
{
    private const string Purple = "#7C3AED";

    public static IEnumerable<object[]> BillRelated() => new[]
    {
        new object[] { "OrderStatus.BillRequested", StatusPresentation.For(OrderStatus.BillRequested) },
        new object[] { "OrderStatus.Billed", StatusPresentation.For(OrderStatus.Billed) },
        new object[] { "TableStatus.Billing", StatusPresentation.For(TableStatus.Billing) },
        new object[] { "BillStatus.Finalized", StatusPresentation.For(BillStatus.Finalized) },
        new object[] { "PaymentStatus.Pending", StatusPresentation.For(PaymentStatus.Pending) },
        new object[] { "PaymentStatus.PartiallyPaid", StatusPresentation.For(PaymentStatus.PartiallyPaid) },
        new object[] { "Billing queue: Invoiced", HotelPOS.Desktop.Modules.Billing.BillQueueItemViewModel.DisplayFor(BillStatus.Finalized, 0m) },
        new object[] { "Billing queue: Partly paid", HotelPOS.Desktop.Modules.Billing.BillQueueItemViewModel.DisplayFor(BillStatus.Finalized, 10m) },
    };

    [Theory]
    [MemberData(nameof(BillRelated))]
    public void EveryBillRelatedState_IsPurple_OnBadgesChipsAndCharts(string name, StatusDisplay display)
    {
        display.Tone.Should().Be(StatusTone.Billing, name);

        foreach (var theme in new[] { "Tokens.Light.xaml", "Tokens.Dark.xaml" })
        {
            var colours = ThemeTokenContractTests.Colours(theme);
            colours[ToneBrushes.Key(display.Tone, ToneBrushKind.Solid)].Should().Be(Purple, $"{name} badge accent ({theme})");
            colours[StatusLabels.AccentBrushKey(display)].Should().Be(Purple, $"{name} chip / donut / legend colour ({theme})");
        }

        var (background, foreground) = ToneBrushes.For(display.Tone, display.Fill);
        background.Should().Be("Brush.BillingSoft", name);
        foreground.Should().Be("Brush.BillingText", name);
    }

    [Theory]
    [InlineData(OrderStatus.Paid)]
    [InlineData(OrderStatus.Completed)]
    public void Paid_IsGreen_OnBadgesChipsAndCharts(OrderStatus status)
    {
        var display = StatusPresentation.For(status);
        var light = ThemeTokenContractTests.Colours("Tokens.Light.xaml");

        display.Tone.Should().Be(StatusTone.Success);
        light[StatusLabels.AccentBrushKey(display)].Should().Be(light["Brush.Success"]);
        light[ToneBrushes.Key(display.Tone, ToneBrushKind.Solid)].Should().Be(light["Brush.Success"]);
        light[StatusLabels.AccentBrushKey(StatusPresentation.For(PaymentStatus.Paid))].Should().Be(light["Brush.Success"]);
    }

    [Fact]
    public void EveryTone_HasItsOwnBrushes_NoToneFallsBackToNeutral()
    {
        var light = ThemeTokenContractTests.Colours("Tokens.Light.xaml");
        foreach (var tone in Enum.GetValues<StatusTone>())
        {
            foreach (var kind in Enum.GetValues<ToneBrushKind>())
            {
                var key = ToneBrushes.Key(tone, kind);
                light.Should().ContainKey(key);
                if (tone != StatusTone.Neutral)
                {
                    key.Should().NotContain("Neutral", $"{tone} {kind} must be mapped explicitly");
                }
            }
        }
    }

    [Fact]
    public void FloorMapAndTableTiles_PaintBillingPurple_NotTheOldLime()
    {
        var designSystem = File.ReadAllText(Path.Combine(DesktopRoot(), "Themes", "DesignSystem.xaml"));

        designSystem.Should().NotContain("BillingFluor", "the Billing tile is purple on both clients");
        designSystem.Should().Contain("<Setter Property=\"Background\" Value=\"{DynamicResource Brush.BillingSoft}\" />");
        designSystem.Should().Contain("<Setter Property=\"BorderBrush\" Value=\"{DynamicResource Brush.Status.Billing}\" />");
        ThemeTokenContractTests.Colours("Tokens.Light.xaml").Keys.Should().NotContain(k => k.Contains("Fluor"));
    }

    private static string DesktopRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "HotelPOS.sln")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests run inside the repository");
        return Path.Combine(directory!.FullName, "src", "HotelPOS.Desktop");
    }
}
