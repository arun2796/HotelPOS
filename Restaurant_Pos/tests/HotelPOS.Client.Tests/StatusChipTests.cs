using Bunit;
using FluentAssertions;
using HotelPOS.Client.Shared;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Presentation;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>Phase 13 (UX9, UIX-012): the status chip shows every one of the twelve semantic states as icon + words, never colour alone.</summary>
public sealed class StatusChipTests : TestContext
{
    public static IEnumerable<object[]> AllStates() => Enum.GetValues<StatusState>().Select(s => new object[] { s });

    [Fact]
    public void ThereAreTwelveStates() => Enum.GetValues<StatusState>().Should().HaveCount(12);

    [Theory]
    [MemberData(nameof(AllStates))]
    public void EveryState_RendersIconLabelAndItsColourFamily(StatusState state)
    {
        var chip = RenderComponent<StatusChip>(p => p.Add(c => c.State, state));
        var expected = StatusStates.Display(state);
        var slug = StatusStates.Slug(state);

        var root = chip.Find("[data-testid=status-badge]");
        root.GetAttribute("data-state").Should().Be(slug);
        root.ClassList.Should().Contain($"st-{slug}");
        root.ClassList.Should().Contain("status-chip");
        root.TextContent.Trim().Should().Be(expected.Label, "the words are always on screen");
        root.QuerySelector("svg")!.GetAttribute("data-icon").Should().Be(expected.Icon, "colour is never the only signal");
        root.ClassList.Should().Contain(expected.Tone.ToString().ToLowerInvariant());
    }

    [Fact]
    public void EveryState_HasADistinctLabel_AndSlug()
    {
        var states = Enum.GetValues<StatusState>();
        states.Select(s => StatusStates.Display(s).Label).Distinct().Should().HaveCount(12);
        states.Select(StatusStates.Slug).Distinct().Should().HaveCount(12);
    }

    [Theory]
    [InlineData(TableStatus.Billing, StatusState.PaymentPending)]
    [InlineData(TableStatus.Preparing, StatusState.Preparing)]
    [InlineData(TableStatus.Ready, StatusState.Ready)]
    [InlineData(TableStatus.Cleaning, StatusState.Cleaning)]
    public void ADomainStatus_FindsItsState_AndKeepsTheDomainWording(TableStatus status, StatusState state)
    {
        var root = RenderComponent<StatusChip>(p => p.Add(c => c.Status, status)).Find("[data-testid=status-badge]");

        root.GetAttribute("data-state").Should().Be(StatusStates.Slug(state));
        root.TextContent.Trim().Should().Be(StatusPresentation.For(status).Label);
        root.QuerySelector("svg").Should().NotBeNull();
    }

    [Theory]
    [InlineData(ChairStatus.Free, StatusState.Available)]
    [InlineData(ChairStatus.Occupied, StatusState.Occupied)]
    [InlineData(ChairStatus.AwaitingBill, StatusState.PaymentPending)]
    [InlineData(ChairStatus.Cleaning, StatusState.Cleaning)]
    [InlineData(ChairStatus.Reserved, StatusState.Reserved)]
    [InlineData(ChairStatus.PaidSeated, StatusState.Completed)]
    public void EveryChairStatus_IsAChipWithIconAndLabel(ChairStatus status, StatusState state)
    {
        var root = RenderComponent<StatusChip>(p => p.Add(c => c.Status, status)).Find("[data-testid=status-badge]");

        root.GetAttribute("data-state").Should().Be(StatusStates.Slug(state));
        root.TextContent.Trim().Should().Be(StatusStates.For(status).Label);
        root.QuerySelector("svg")!.GetAttribute("data-icon").Should().Be(StatusStates.For(status).Icon);
    }

    [Fact]
    public void AStatusWithNoSemanticState_KeepsItsToneColours_AndStillShowsIconAndWords()
    {
        var root = RenderComponent<StatusChip>(p => p.Add(c => c.Status, OrderStatus.Cancelled)).Find("[data-testid=status-badge]");

        root.HasAttribute("data-state").Should().BeFalse("Cancelled belongs to none of the twelve families");
        root.ClassList.Should().NotContain(c => c.StartsWith("st-"));
        root.TextContent.Trim().Should().Be(StatusPresentation.For(OrderStatus.Cancelled).Label);
        root.QuerySelector("svg").Should().NotBeNull();
    }

    [Fact]
    public void Compact_KeepsTheWordsForScreenReadersAndTheTooltip()
    {
        var root = RenderComponent<StatusChip>(p => p.Add(c => c.State, StatusState.Offline).Add(c => c.Compact, true)).Find("[data-testid=status-badge]");

        root.ClassList.Should().Contain("compact");
        root.GetAttribute("title").Should().Be(StatusPresentation.Offline.Label);
        root.TextContent.Trim().Should().Be(StatusPresentation.Offline.Label);
        root.QuerySelector("svg").Should().NotBeNull();
    }

    [Fact]
    public void ADisplay_FindsItsState_AndStatusBadgeIsAThinWrapperAroundTheChip()
    {
        var display = StatusPresentation.For(TableStatus.Ready);
        var viaDisplay = RenderComponent<StatusChip>(p => p.Add(c => c.Display, display)).Find("[data-testid=status-badge]");
        var viaBadge = RenderComponent<StatusBadge>(p => p.Add(c => c.Display, display)).Find("[data-testid=status-badge]");

        viaDisplay.GetAttribute("data-state").Should().Be("ready");
        viaBadge.GetAttribute("data-state").Should().Be("ready");
        viaBadge.ClassList.Should().Contain("solid");
    }

    // Phase 13: every floor-map tile carries an icon-only chip whose words stay for screen readers, so the plan is not colour-only.
    [Fact]
    public void EveryFloorTile_CarriesACompactChipWithItsStateAndWords()
    {
        var layout = new HotelPOS.Contracts.Floor.FloorLayoutDto
        {
            SectionId = 1, SectionName = "Hall",
            Tables = new[]
            {
                new HotelPOS.Contracts.Floor.FloorTableDto { TableId = 1, Code = "T01", Capacity = 4, HasLayout = true, PosX = 24, PosY = 24, Width = 120, Height = 80 },
                new HotelPOS.Contracts.Floor.FloorTableDto { TableId = 2, Code = "T02", Capacity = 4, HasLayout = true, PosX = 168, PosY = 24, Width = 120, Height = 80 },
            },
        };
        var tables = new Dictionary<int, HotelPOS.Contracts.Floor.TableDto>
        {
            [1] = new() { Id = 1, Code = "T01", Capacity = 4, IsActive = true, Status = TableStatus.Preparing },
            [2] = new() { Id = 2, Code = "T02", Capacity = 4, IsActive = true, Status = TableStatus.Available },
        };

        var map = RenderComponent<FloorMap>(p => p.Add(c => c.Layout, layout).Add(c => c.Tables, tables));

        var chips = map.FindAll("[data-testid=floor-tile] [data-testid=status-badge]");
        chips.Should().HaveCount(2);
        chips.Select(c => c.GetAttribute("data-state")).Should().Equal("preparing", "available");
        chips.Should().OnlyContain(c => c.ClassList.Contains("compact") && c.QuerySelector("svg") != null);
        chips.Select(c => c.GetAttribute("title")).Should().Equal("Preparing", "Available");
    }
}
