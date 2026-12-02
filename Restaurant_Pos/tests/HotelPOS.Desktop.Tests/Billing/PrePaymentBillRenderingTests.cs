using FluentAssertions;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Print;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;
using Xunit;

namespace HotelPOS.Desktop.Tests.Billing;

public sealed class PrePaymentBillRenderingTests
{
    [Fact]
    public void EscPosLayout_LabelsUnpaidPrePaymentBill_AsPrePaymentBill_NotTaxInvoice()
    {
        var doc = new InvoiceDocument
        {
            BillId = 1,
            BillNumber = 42,
            InvoiceNumber = null,
            IssuedAtUtc = DateTime.UtcNow,
            PrintedAtUtc = DateTime.UtcNow,
            RestaurantName = "Hotel Test",
            CurrencySymbol = "₹",
            TableCode = "T01",
            OrderNumber = 1001,
            WaiterName = "Asha",
            GuestCount = 2,
            Lines = new[]
            {
                new InvoiceLine
                {
                    Name = "Chicken Biryani (Half)",
                    Quantity = 1,
                    UnitPrice = 220m,
                    LineSubtotal = 220m,
                    TaxRatePercent = 5m,
                    TaxAmount = 11m,
                },
            },
            Subtotal = 220m,
            TaxableAmount = 220m,
            TaxRows = new[]
            {
                new TaxRow { Label = "CGST 2.5%", RatePercent = 2.5m, TaxableAmount = 220m, TaxAmount = 5.50m },
                new TaxRow { Label = "SGST 2.5%", RatePercent = 2.5m, TaxableAmount = 220m, TaxAmount = 5.50m },
            },
            TaxAmount = 11m,
            GrandTotal = 231m,
            BalanceDue = 231m,
        };

        var lines = EscPosRenderer.Layout(doc, 48, "₹").Select(l => l.Text).ToList();
        lines.Should().Contain("PRE-PAYMENT BILL");
        lines.Should().NotContain("TAX INVOICE");
        lines.Should().Contain(l => l.Contains("Bill #42", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TableDetailsViewModel_PreviewAndPrintPrePaymentBill_InvokeDocumentPrinterWithUnpaidBill()
    {
        var ordersApi = Substitute.For<IOrdersApi>();
        ordersApi.GetAsync(10, Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
            {
                Id = 10,
                OrderNumber = 1010,
                TableId = 1,
                TableCode = "T01",
                Status = OrderStatus.BillRequested,
                Bill = new OrderBillDto { Id = 77, BillNumber = 42, Status = BillStatus.Open, GrandTotal = 231m },
            }));
        ordersApi.GetBillAsync(77, Arg.Any<CancellationToken>())
            .Returns(ApiResult<BillDetailDto>.Ok(new BillDetailDto
            {
                Id = 77,
                BillNumber = 42,
                OrderId = 10,
                OrderNumber = 1010,
                TableCode = "T01",
                Status = BillStatus.Open,
                FoodSubtotal = 220m,
                TaxableAmount = 220m,
                TaxAmount = 11m,
                GrandTotal = 231m,
                BalanceDue = 231m,
            }));

        var printer = Substitute.For<IDocumentPrinter>();
        var vm = new TableDetailsViewModel(
            Substitute.For<IFloorApi>(),
            ordersApi,
            Substitute.For<ILocalDraftStore>(),
            Substitute.For<INavigationService>(),
            Substitute.For<IDialogService>(),
            Substitute.For<INotificationService>(),
            _ => { },
            () => Task.CompletedTask,
            canTakeOrders: true,
            printer: printer);

        vm.Show(new TableTileViewModel(new TableDto
        {
            Id = 1,
            Code = "T01",
            Status = TableStatus.Occupied,
            CurrentOrderId = 10,
        }, DateTime.UtcNow));

        await Task.Delay(50);

        vm.CanPreviewOrPrintBill.Should().BeTrue();
        await vm.PreviewPrePaymentBillCommand.ExecuteAsync(null);
        await vm.PrintPrePaymentBillCommand.ExecuteAsync(null);

        await printer.Received(1).PreviewAsync(PrintDocumentType.Invoice, 77, ModuleRegistry.Tables);
        await printer.Received(1).PrintAsync(PrintDocumentType.Invoice, 77);
    }
}

// FLR-001: the desktop table screen showed only Table.CurrentOrderId, so groups B and C were unreachable and group A's
// order (with its Request bill / Cancel buttons) was presented as the table's order.
public sealed class TableGroupsViewModelTests
{
    [Fact]
    public async Task TableDetailsViewModel_WithTwoGroups_OpensNoOrder_UntilAGroupIsChosen()
    {
        var ordersApi = Substitute.For<IOrdersApi>();
        ordersApi.GetAsync(10, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Order(10, 1010, OrderStatus.Preparing)));
        ordersApi.GetAsync(11, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Order(11, 1011, OrderStatus.Served)));
        var vm = NewViewModel(ordersApi);

        vm.Show(new TableTileViewModel(TwoGroupTable(), DateTime.UtcNow));
        await Task.Delay(100);

        vm.Order.Should().BeNull("the table has two groups and nobody chose one");
        vm.HasSeveralGroups.Should().BeTrue();
        vm.GroupChoices.Select(g => (g.Letter, g.OrderId)).Should().Equal(("A", 10), ("B", 11));
        vm.ShowRequestBill.Should().BeFalse();
        vm.ShowCancelOrder.Should().BeFalse();
        await ordersApi.DidNotReceive().GetAsync(10, Arg.Any<CancellationToken>());

        await vm.SelectGroupCommand.ExecuteAsync(vm.GroupChoices[1]);

        vm.Order!.Id.Should().Be(11);
        vm.SelectedGroupLetter.Should().Be("B");
    }

    [Fact]
    public async Task TableDetailsViewModel_WithOneGroup_StillOpensItsOrderDirectly()
    {
        var ordersApi = Substitute.For<IOrdersApi>();
        ordersApi.GetAsync(10, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Order(10, 1010, OrderStatus.Preparing)));
        var vm = NewViewModel(ordersApi);
        var table = TwoGroupTable() with
        {
            BillLetters = new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 10, OrderNumber = 1010, ChairNumbers = new[] { 1, 2 } } },
        };

        vm.Show(new TableTileViewModel(table, DateTime.UtcNow));
        await Task.Delay(100);

        vm.HasSeveralGroups.Should().BeFalse();
        vm.Order!.Id.Should().Be(10);
    }

    private static TableDetailsViewModel NewViewModel(IOrdersApi ordersApi) => new(
        Substitute.For<IFloorApi>(),
        ordersApi,
        Substitute.For<ILocalDraftStore>(),
        Substitute.For<INavigationService>(),
        Substitute.For<IDialogService>(),
        Substitute.For<INotificationService>(),
        _ => { },
        () => Task.CompletedTask,
        canTakeOrders: true);

    private static TableDto TwoGroupTable() => new()
    {
        Id = 1,
        Code = "T01",
        Capacity = 4,
        Status = TableStatus.Preparing,
        CurrentOrderId = 10,
        BillLetters = new[]
        {
            new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 10, OrderNumber = 1010, ChairNumbers = new[] { 1, 2 }, WaiterName = "waiter1" },
            new BillLetterDto { Letter = "B", State = BillLetterState.Mine, OrderId = 11, OrderNumber = 1011, ChairNumbers = new[] { 3 }, WaiterName = "waiter1" },
            new BillLetterDto { Letter = "C", State = BillLetterState.Free },
            new BillLetterDto { Letter = "D", State = BillLetterState.Free },
        },
    };

    private static OrderDetailDto Order(int id, int number, OrderStatus status) => new()
    {
        Id = id,
        OrderNumber = number,
        TableId = 1,
        TableCode = "T01",
        Status = status,
        CanModify = true,
    };
}
