using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Billing.Queries;
using HotelPOS.Application.Features.Print.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Billing;

// Final gap closure (BIL-007, RPT-006): an issued invoice is a historical document. Reprinting it after the menu or the seller settings
// changed must show what was true when it was issued: the seller block, the item names and prices, the HSN codes and the tax rates.
public class HistoricalDocumentTests : CashTestBase
{
    public HistoricalDocumentTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    protected override bool OpensCounterShifts => true;

    [Fact]
    public async Task ReprintingAnOldInvoiceAndReceipt_AfterTheMenuAndSellerSettingsChanged_ShowsTheOriginalValues()
    {
        var v = await VenueAsync();
        await SetSettingAsync(SettingKeys.RestaurantName, "Hotel Saravana Bhavan");
        await SetSettingAsync(SettingKeys.Address, "12 Temple Road, Madurai");
        await SetSettingAsync(SettingKeys.Phone, "0452 111 2222");
        await SetSettingAsync(SettingKeys.Gstin, "33ABCDE1234F1Z5");
        await QueryAsync(db => db.MenuItems.ExecuteUpdateAsync(s => s.SetProperty(m => m.HsnSac, "996331")));
        var bill = await BillAsync(v, v.Tables[0]);
        AsCashierA(v);
        var paid = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 525m), Guid.NewGuid()))).Value;
        paid.InvoiceNumber.Should().NotBeNull();

        var invoiceThen = (await SendAsAdminAsync(new GetInvoiceDocumentQuery(paid.Id))).Value;
        var receiptThen = (await SendAsAdminAsync(new GetReceiptDocumentQuery(paid.Payments.Single().Id))).Value;
        invoiceThen.RestaurantName.Should().Be("Hotel Saravana Bhavan");
        invoiceThen.Lines.Single().Should().Match<HotelPOS.Contracts.Print.InvoiceLine>(l =>
            l.Name == "Chicken Biryani" && l.UnitPrice == 250m && l.HsnSac == "996331" && l.TaxRatePercent == 5m);

        // The restaurant is renamed and moved, gets a new GSTIN, renames the dish, reprices it, changes its HSN and the tax rate.
        await SetSettingAsync(SettingKeys.RestaurantName, "New Name Restaurant");
        await SetSettingAsync(SettingKeys.Address, "99 New Street, Chennai");
        await SetSettingAsync(SettingKeys.Phone, "044 999 0000");
        await SetSettingAsync(SettingKeys.Gstin, "29AAAAA0000A1Z5");
        await QueryAsync(db => db.MenuItems.ExecuteUpdateAsync(s => s
            .SetProperty(m => m.Name, "Dum Biryani Special").SetProperty(m => m.Price, 400m).SetProperty(m => m.HsnSac, "210690")));
        await QueryAsync(db => db.Taxes.ExecuteUpdateAsync(s => s.SetProperty(t => t.RatePercent, 18m)));

        var invoiceNow = (await SendAsAdminAsync(new GetInvoiceDocumentQuery(paid.Id))).Value;
        var receiptNow = (await SendAsAdminAsync(new GetReceiptDocumentQuery(paid.Payments.Single().Id))).Value;
        var billNow = (await SendAsAdminAsync(new GetBillQuery(paid.Id))).Value;

        invoiceNow.InvoiceNumber.Should().Be(invoiceThen.InvoiceNumber);
        (invoiceNow.RestaurantName, invoiceNow.Address, invoiceNow.Phone, invoiceNow.Gstin)
            .Should().Be((invoiceThen.RestaurantName, invoiceThen.Address, invoiceThen.Phone, invoiceThen.Gstin), "the seller block is frozen at the invoice");
        invoiceNow.Gstin.Should().Be("33ABCDE1234F1Z5");
        invoiceNow.Lines.Select(l => (l.Name, l.UnitPrice, l.HsnSac, l.TaxRatePercent, l.LineSubtotal, l.TaxAmount))
            .Should().Equal(invoiceThen.Lines.Select(l => (l.Name, l.UnitPrice, l.HsnSac, l.TaxRatePercent, l.LineSubtotal, l.TaxAmount)),
                "item names, prices, HSN and tax rates are as sold");
        (invoiceNow.Subtotal, invoiceNow.TaxableAmount, invoiceNow.GrandTotal).Should().Be((invoiceThen.Subtotal, invoiceThen.TaxableAmount, invoiceThen.GrandTotal));
        invoiceNow.TaxRows.Select(t => (t.Label, t.TaxAmount)).Should().Equal(invoiceThen.TaxRows.Select(t => (t.Label, t.TaxAmount)));
        receiptNow.RestaurantName.Should().Be(receiptThen.RestaurantName).And.Be("Hotel Saravana Bhavan");
        (receiptNow.Amount, receiptNow.GrandTotal).Should().Be((receiptThen.Amount, receiptThen.GrandTotal));
        billNow.Items.Single().DisplayName.Should().Be("Chicken Biryani");
        (billNow.GrandTotal, billNow.TaxAmount).Should().Be((paid.GrandTotal, paid.TaxAmount));
    }
}
