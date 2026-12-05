using FluentAssertions;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Client.Services;
using Xunit;

namespace HotelPOS.Client.Tests;

public class KitchenRulesTests
{
    [Fact]
    public void Timing_FollowsTheWarnAndLateMinutes_FromSettings()
    {
        var settings = new[]
        {
            new SettingDto { Key = SettingKeys.KitchenWarnMinutes, Value = "8" },
            new SettingDto { Key = SettingKeys.KitchenLateMinutes, Value = "5" }, // smaller than warn: late is raised to warn, like the desktop
        };

        var (warn, late) = KitchenRules.ReadTiming(settings);
        var created = new DateTime(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);

        warn.Should().Be(8);
        late.Should().Be(8);
        KitchenRules.Timing(created, created.AddMinutes(7.9), warn, late).Should().Be(TicketTiming.Normal);
        KitchenRules.Timing(created, created.AddMinutes(8), warn, late).Should().Be(TicketTiming.Late);
        KitchenRules.ReadTiming(null).Should().Be((KitchenRules.DefaultWarnMinutes, KitchenRules.DefaultLateMinutes));
        KitchenRules.ReadTiming(new[] { new SettingDto { Key = SettingKeys.KitchenWarnMinutes, Value = "abc" } }).Warn.Should().Be(KitchenRules.DefaultWarnMinutes);
    }

    [Theory]
    [InlineData(KitchenOrderStatus.New, TicketColumn.New, "accept")]
    // KT1: nothing becomes Accepted any more; a row persisted that way is cooking, so it sits in Preparing and can only be finished.
    [InlineData(KitchenOrderStatus.Accepted, TicketColumn.Preparing, "ready")]
    [InlineData(KitchenOrderStatus.Preparing, TicketColumn.Preparing, "ready")]
    [InlineData(KitchenOrderStatus.Ready, TicketColumn.Ready, "serve,recall")]
    public void ColumnsAndActions_MatchTheDesktopKitchenDisplay(KitchenOrderStatus status, TicketColumn column, string actions)
    {
        KitchenRules.ColumnOf(status).Should().Be(column);
        string.Join(",", KitchenRules.ActionsFor(status)).Should().Be(actions);
    }

    [Theory]
    // Takeaway Ready: Hand over is the single primary action when the viewer holds kitchen.handover; Served would close it a second way.
    [InlineData(OrderType.Takeaway, true, true, "handover,recall", KitchenRules.ReadyHandoverHint)]
    [InlineData(OrderType.Delivery, true, true, "handover,recall", KitchenRules.ReadyHandoverHint)]
    // Kitchen role (kitchen.operate only) keeps Served for takeaway; the cashier (handover only) keeps Hand over.
    [InlineData(OrderType.Takeaway, true, false, "serve,recall", KitchenRules.ReadyTakeawayHint)]
    [InlineData(OrderType.Takeaway, false, true, "handover", KitchenRules.ReadyHandoverHint)]
    [InlineData(OrderType.DineIn, true, true, "serve,recall", KitchenRules.ReadyDineInHint)]
    // Read-only Admin monitoring: no buttons, neutral wording.
    [InlineData(OrderType.DineIn, false, false, "", KitchenRules.WaitingHint)]
    [InlineData(OrderType.Takeaway, false, false, "", KitchenRules.WaitingHint)]
    public void ReadyTicket_OffersOnePrimaryAction_AndMatchingHint(OrderType type, bool canOperate, bool canHandover, string actions, string hint)
    {
        var ticket = new KitchenTicketDto { Id = 1, Status = KitchenOrderStatus.Ready, OrderType = type };

        string.Join(",", KitchenRules.ActionsFor(ticket, canOperate, canRecall: true, canHandover)).Should().Be(actions);
        KitchenRules.PickupHint(ticket, canOperate, canHandover).Should().Be(hint);
        hint.Should().NotContain("Waiting for waiter pickup");
    }

    [Fact]
    public void CompletedAndCancelled_HaveNoColumnAndNoActions()
    {
        KitchenRules.ColumnOf(KitchenOrderStatus.Completed).Should().BeNull();
        KitchenRules.ColumnOf(KitchenOrderStatus.Cancelled).Should().BeNull();
        KitchenRules.ActionsFor(KitchenOrderStatus.Completed).Should().BeEmpty();
        KitchenRules.Label(KitchenRules.Complete).Should().Be("Picked");
        KitchenRules.EndpointAction(KitchenRules.Accept).Should().Be(KitchenRules.Start);
    }

    [Fact]
    public void ElapsedText_AndAddedItemsTag()
    {
        var created = new DateTime(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);

        KitchenRules.ElapsedText(created, created.AddMinutes(12)).Should().Be("12 min");
        KitchenRules.ElapsedText(created, created.AddMinutes(83)).Should().Be("1 h 23 min");
        KitchenRules.ElapsedText(created, created.AddMinutes(-2)).Should().Be("0 min");
        KitchenRules.ElapsedText(created, created.AddHours(23).AddMinutes(59)).Should().Be("23 h 59 min");
        KitchenRules.ElapsedText(created, created.AddHours(24)).Should().Be("1 d 0 h");
        KitchenRules.ElapsedText(created, created.AddHours(246).AddMinutes(24)).Should().Be("10 d 6 h", "not 246 h 24 min");
        KitchenRules.IsAddedItems(new KitchenTicketDto { BatchNumber = 2 }).Should().BeTrue();
        KitchenRules.IsAddedItems(new KitchenTicketDto { BatchNumber = 1 }).Should().BeFalse();
    }
}
