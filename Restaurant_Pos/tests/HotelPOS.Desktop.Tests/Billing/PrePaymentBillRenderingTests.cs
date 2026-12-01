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
