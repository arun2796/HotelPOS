using Bunit;
using FluentAssertions;
using HotelPOS.Client.Shared;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Presentation;
using Xunit;

namespace HotelPOS.Client.Tests;

// Client UAT 2026-12-09: the order's kitchen, fulfilment and payment states are derived once (OrderProgress, used by the server) and shown
// separately on the phone card, so a paid takeaway that is still cooking never reads as finished.
public sealed class OrderProgressTests : TestContext
{
    [Theory]
    [InlineData(OrderStatus.Paid, 1, true)]
    [InlineData(OrderStatus.Paid, 0, false)]
    [InlineData(OrderStatus.Billed, 0, true)]
    [InlineData(OrderStatus.Submitted, 1, true)]
    [InlineData(OrderStatus.Draft, 0, true)]
    [InlineData(OrderStatus.Completed, 0, false)]
    [InlineData(OrderStatus.Cancelled, 1, false)]
    public void OperationallyActive_KeepsAPaidOrderWhileATicketIsOpen(OrderStatus status, int openTickets, bool active) =>
        OrderProgress.IsOperationallyActive(status, openTickets).Should().Be(active);

    [Fact]
    public void Kitchen_TheLeastAdvancedOpenTicketSpeaksForTheOrder()
    {
        OrderProgress.Kitchen(new TicketTally(0, 0, 0, 0)).Should().BeNull();
        OrderProgress.Kitchen(new TicketTally(1, 0, 1, 1)).Should().Be(KitchenOrderStatus.New);
        OrderProgress.Kitchen(new TicketTally(0, 1, 1, 0)).Should().Be(KitchenOrderStatus.Preparing);
        OrderProgress.Kitchen(new TicketTally(0, 0, 1, 2)).Should().Be(KitchenOrderStatus.Ready);
        OrderProgress.Kitchen(new TicketTally(0, 0, 0, 3)).Should().Be(KitchenOrderStatus.Completed);
    }

    [Fact]
    public void Fulfilment_AndPayment_AreIndependent()
    {
        OrderProgress.Fulfillment(OrderStatus.Paid, new TicketTally(0, 1, 0, 0)).Should().Be(OrderFulfillmentState.Pending);
        OrderProgress.Fulfillment(OrderStatus.Paid, new TicketTally(0, 0, 1, 1)).Should().Be(OrderFulfillmentState.AwaitingCollection);
        OrderProgress.Fulfillment(OrderStatus.Billed, new TicketTally(0, 0, 0, 1)).Should().Be(OrderFulfillmentState.HandedOver);
        OrderProgress.Fulfillment(OrderStatus.Draft, default).Should().Be(OrderFulfillmentState.None);

        OrderProgress.Payment(OrderStatus.Submitted, default).Should().Be(OrderPaymentState.Unpaid);
        OrderProgress.Payment(OrderStatus.BillRequested, new BillTally(1, 1, 300m, 0m, 0)).Should().Be(OrderPaymentState.BillRequested);
        OrderProgress.Payment(OrderStatus.Billed, new BillTally(1, 1, 300m, 100m, 0)).Should().Be(OrderPaymentState.PartiallyPaid);
        OrderProgress.Payment(OrderStatus.Paid, new BillTally(1, 0, 300m, 300m, 0)).Should().Be(OrderPaymentState.Paid);
        OrderProgress.Payment(OrderStatus.Completed, new BillTally(1, 0, 300m, 300m, 1)).Should().Be(OrderPaymentState.Refunded);

        OrderProgress.BalanceDue(OrderStatus.Billed, new BillTally(1, 1, 300m, 100m, 0)).Should().Be(200m);
        OrderProgress.BalanceDue(OrderStatus.Paid, new BillTally(1, 0, 300m, 300m, 0)).Should().Be(0m);
    }

    [Fact]
    public void EveryPaymentAndFulfilmentState_HasALabelAToneAndAnIcon()
    {
        foreach (var state in Enum.GetValues<OrderPaymentState>())
        {
            var display = StatusPresentation.For(state);
            display.Label.Should().NotBeNullOrWhiteSpace();
            display.Icon.Should().NotBeNullOrWhiteSpace();
        }

        foreach (var state in Enum.GetValues<OrderFulfillmentState>())
        {
            foreach (var type in Enum.GetValues<OrderType>())
            {
                StatusPresentation.For(state, type).Label.Should().NotBeNullOrWhiteSpace();
            }
        }

        StatusPresentation.ForOrderKitchen(KitchenOrderStatus.Completed, OrderType.DineIn).Label.Should().Be("Served");
        StatusPresentation.ForOrderKitchen(KitchenOrderStatus.Completed, OrderType.Takeaway).Label.Should().Be("Handed over");
        StatusPresentation.ForOrderKitchen(KitchenOrderStatus.New, OrderType.Takeaway).Label.Should().Be(StatusPresentation.SentToKitchen);
    }

    [Fact]
    public void PhoneCard_ShowsKitchenAndPaymentSeparately_ForAPaidTakeawayStillCooking()
    {
        var card = RenderComponent<OrderCard>(p => p.Add(c => c.Order, new OrderSummaryDto
        {
            Id = 1,
            OrderNumber = 1001,
            OrderType = OrderType.Takeaway,
            TableCode = "TA-1001",
            CustomerName = "Ravi",
            Status = OrderStatus.Paid,
            KitchenStatus = KitchenOrderStatus.Preparing,
            TicketCount = 1,
            OpenTicketCount = 1,
            PaymentState = OrderPaymentState.Paid,
            FulfillmentState = OrderFulfillmentState.Pending,
            ApproxTotal = 250m,
            BillTotal = 262.5m,
        }));

        card.Find("[data-testid=order-kitchen]").TextContent.Should().Contain("Preparing");
        card.Find("[data-testid=order-payment]").TextContent.Should().Contain("Paid");
        card.Find("[data-testid=order-customer]").TextContent.Should().Contain("Ravi");
        card.Find(".order-card-total").TextContent.Should().NotContain("approx.", "a billed order shows its bill total");
        card.Find("[data-testid=kitchen-progress] .timeline-step.current").GetAttribute("data-step").Should().Be("Preparing",
            "the steps follow the kitchen, not the bill: paid does not mean served");
    }

    [Fact]
    public void PhoneCard_ShowsTheBalanceOfAPartlyPaidOrder()
    {
        var card = RenderComponent<OrderCard>(p => p.Add(c => c.Order, new OrderSummaryDto
        {
            Id = 2,
            OrderNumber = 1002,
            OrderType = OrderType.Takeaway,
            Status = OrderStatus.Billed,
            KitchenStatus = KitchenOrderStatus.Completed,
            TicketCount = 1,
            PaymentState = OrderPaymentState.PartiallyPaid,
            FulfillmentState = OrderFulfillmentState.HandedOver,
            BillTotal = 300m,
            PaidAmount = 100m,
            BalanceDue = 200m,
        }));

        card.Find("[data-testid=order-payment]").TextContent.Should().Contain("Partially paid");
        card.Find("[data-testid=order-due]").TextContent.Should().Contain("200");
    }
}
