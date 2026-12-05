using FluentAssertions;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Presentation;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>Every status enum member the UI shows must map to a label, a tone and an icon; a new member fails here until it is mapped.</summary>
public sealed class StatusPresentationTests
{
    public static IEnumerable<object[]> AllStatuses() =>
        All<OrderStatus>(StatusPresentation.For)
            .Concat(All<KitchenOrderStatus>(StatusPresentation.For))
            .Concat(All<OrderItemStatus>(StatusPresentation.For))
            .Concat(All<TableStatus>(StatusPresentation.For))
            .Concat(All<BillStatus>(StatusPresentation.For))
            .Concat(All<PaymentStatus>(StatusPresentation.For))
            .Concat(All<PaymentRecordStatus>(StatusPresentation.For))
            .Concat(All<CashShiftStatus>(StatusPresentation.For))
            .Concat(All<BusinessDayStatus>(StatusPresentation.For))
            .Concat(All<BackupStatus>(StatusPresentation.For))
            .Concat(All<OrderType>(StatusPresentation.For));

    private static IEnumerable<object[]> All<T>(Func<T, StatusDisplay> map) where T : struct, Enum =>
        Enum.GetValues<T>().Select(v => new object[] { $"{typeof(T).Name}.{v}", map(v) });

    [Theory]
    [MemberData(nameof(AllStatuses))]
    public void EveryMember_HasALabelAToneAndAnIcon(string name, StatusDisplay display)
    {
        display.Label.Should().NotBeNullOrWhiteSpace(name);
        display.Icon.Should().NotBeNullOrWhiteSpace(name, "colour is never the only signal");
        Enum.IsDefined(display.Tone).Should().BeTrue(name);
        display.Label.Skip(1).Any(char.IsUpper).Should().BeFalse($"{name} must not show a raw enum name");
    }

    [Fact]
    public void UnknownMember_Throws()
    {
        var act = () => StatusPresentation.For((OrderStatus)999);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ReadyIsSolidSuccess_AvailableIsSoftSuccess()
    {
        StatusPresentation.For(TableStatus.Ready).Should().Be(new StatusDisplay("Ready", StatusTone.Success, "check", StatusFill.Solid));
        StatusPresentation.For(TableStatus.Available).Tone.Should().Be(StatusTone.Success);
        StatusPresentation.For(TableStatus.Available).Fill.Should().Be(StatusFill.Soft);
        StatusPresentation.For(OrderStatus.Paid).Fill.Should().Be(StatusFill.Solid);
        StatusPresentation.For(OrderStatus.Completed).Fill.Should().Be(StatusFill.Solid);
    }

    [Theory]
    [InlineData(TableStatus.Occupied, StatusTone.Info)]
    [InlineData(TableStatus.Ordering, StatusTone.Info)]
    [InlineData(TableStatus.Preparing, StatusTone.Warning)]
    [InlineData(TableStatus.Billing, StatusTone.Billing)]
    [InlineData(TableStatus.OutOfService, StatusTone.Neutral)]
    public void TableTones_FollowTheMap(TableStatus status, StatusTone tone) =>
        StatusPresentation.For(status).Tone.Should().Be(tone);

    // Owner palette 2026-12-05: every bill-related state is the Billing (purple) tone on both clients; Paid stays green,
    // Preparing amber, Ready solid.
    public static IEnumerable<object[]> BillRelated() => new[]
    {
        new object[] { "OrderStatus.BillRequested", StatusPresentation.For(OrderStatus.BillRequested) },
        new object[] { "OrderStatus.Billed", StatusPresentation.For(OrderStatus.Billed) },
        new object[] { "TableStatus.Billing", StatusPresentation.For(TableStatus.Billing) },
        new object[] { "BillStatus.Finalized", StatusPresentation.For(BillStatus.Finalized) },
        new object[] { "PaymentStatus.Pending", StatusPresentation.For(PaymentStatus.Pending) },
        new object[] { "PaymentStatus.PartiallyPaid", StatusPresentation.For(PaymentStatus.PartiallyPaid) },
        new object[] { "ChairStatus.AwaitingBill", StatusStates.For(ChairStatus.AwaitingBill) },
        new object[] { "StatusState.PaymentPending", StatusStates.Display(StatusState.PaymentPending) },
        new object[] { "StatusState.PartiallyPaid", StatusStates.Display(StatusState.PartiallyPaid) },
    };

    [Theory]
    [MemberData(nameof(BillRelated))]
    public void EveryBillRelatedState_IsTheBillingTone_AndTheWebChipIsBilling(string name, StatusDisplay display)
    {
        display.Tone.Should().Be(StatusTone.Billing, name);
        HotelPOS.Client.Services.StatusLabels.Chip(display).Should().Be("billing", $"{name} must use the purple .billing chip on the web");
    }

    [Fact]
    public void PaidIsSuccess_PreparingIsWarning_ReadyIsSolidSuccess()
    {
        StatusPresentation.For(OrderStatus.Paid).Tone.Should().Be(StatusTone.Success);
        StatusPresentation.For(BillStatus.Settled).Tone.Should().Be(StatusTone.Success);
        StatusPresentation.For(PaymentStatus.Paid).Tone.Should().Be(StatusTone.Success);
        StatusPresentation.For(OrderStatus.Preparing).Tone.Should().Be(StatusTone.Warning);
        StatusPresentation.For(TableStatus.Preparing).Tone.Should().Be(StatusTone.Warning);
        StatusPresentation.For(OrderStatus.Ready).Should().Be(new StatusDisplay("Ready", StatusTone.Success, "check", StatusFill.Solid));
    }

    [Fact]
    public void BillingIsTheLastTone_SoTheOlderIntegerValuesAreKept()
    {
        ((int)StatusTone.Neutral).Should().Be(0);
        ((int)StatusTone.Danger).Should().Be(4);
        ((int)StatusTone.Billing).Should().Be(5);
        Enum.GetValues<StatusTone>().Max().Should().Be(StatusTone.Billing);
    }

    [Fact]
    public void EveryTone_HasAnExplicitWebClass_NeutralIsTheOnlyEmptyOne()
    {
        foreach (var tone in Enum.GetValues<StatusTone>())
        {
            var css = HotelPOS.Client.Services.StatusLabels.Tone(tone);
            if (tone == StatusTone.Neutral)
            {
                css.Should().BeEmpty();
            }
            else
            {
                css.Should().Be(tone.ToString().ToLowerInvariant(), "the class is what app.css styles (.chip.<tone>, .status-badge.<tone>, .kpi.<tone>)");
            }
        }
    }

    [Fact]
    public void Delayed_IsDanger()
    {
        StatusPresentation.Delayed.Tone.Should().Be(StatusTone.Danger);
        StatusPresentation.Delayed.Label.Should().Be("Delayed");
    }
}
