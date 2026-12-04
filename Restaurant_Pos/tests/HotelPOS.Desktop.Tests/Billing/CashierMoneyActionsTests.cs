using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Tests.Support;
using NSubstitute;
using static HotelPOS.Desktop.Modules.Billing.CashierWorkspaceView;

namespace HotelPOS.Desktop.Tests.Billing;

// Phase 19 wave B: the Phase 10 money actions on the bill (reversal rows and Reverse, line discount) and what the server's capability list switches
// off. The view model owns no money rule: these tests pin what is shown, what is asked and what request goes out.
public sealed class CashierMoneyActionsTests
{
    private readonly IBillingApi _api = Substitute.For<IBillingApi>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly INotificationService _notifications = Substitute.For<INotificationService>();

    public CashierMoneyActionsTests()
    {
        _api.GetPaymentMethodsAsync(false, Arg.Any<CancellationToken>()).Returns(ApiResult<List<PaymentMethodDto>>.Ok(new List<PaymentMethodDto>
        {
            new() { Id = 1, Name = "Cash", Code = "CASH", IsCash = true, IsActive = true },
        }));
    }

    [Fact]
    public async Task APaymentOnAFinalizedInvoice_OffersReverse_AndTheReversalRowIsShownButNeverReversible()
    {
        var vm = await OpenAsync(Bill(BillStatus.Finalized, payments: new[]
        {
            new PaymentDto { Id = 11, MethodName = "Card", Amount = 300m, Reference = "AUTH1", CanReverse = true },
            new PaymentDto { Id = 12, MethodName = "Cash", Amount = -200m, IsReversal = true, RefundOfPaymentId = 10, RefundReason = "wrong amount" },
        }));

        var rows = vm.PaymentRows;

        rows.Should().HaveCount(2);
        rows[0].Label.Should().Be("Card · AUTH1");
        rows[0].CanReverse.Should().BeTrue();
        rows[0].IsReversal.Should().BeFalse();
        rows[1].Label.Should().Be("Reversed · Cash · wrong amount");
        rows[1].IsReversal.Should().BeTrue();
        rows[1].CanReverse.Should().BeFalse("a reversal row is the undo; it cannot be undone again");
        rows[1].Amount.Should().Be(Money.Format(-200m));
        vm.Dispose();
    }

    [Fact]
    public async Task WithoutThePermission_ReverseIsNotOffered_EvenOnAReversiblePayment()
    {
        // The server's capability list for this bill leaves out bill.reverse-payment (the caller does not hold it and no approval path exists).
        var vm = await OpenAsync(
            Bill(BillStatus.Finalized, payments: new[] { new PaymentDto { Id = 11, MethodName = "Card", Amount = 300m, CanReverse = true } }),
            capabilities: new[] { BillActions.Pay, BillActions.Print });

        vm.PaymentRows.Should().ContainSingle().Which.CanReverse.Should().BeFalse();
        vm.Dispose();
    }

    [Fact]
    public async Task AnApprovalOnlyCapability_StillOffersReverse()
    {
        var vm = await OpenAsync(
            Bill(BillStatus.Finalized, payments: new[] { new PaymentDto { Id = 11, MethodName = "Card", Amount = 300m, CanReverse = true } }),
            capabilities: new[] { BillActions.ReversePayment + BillActions.ApprovalSuffix });

        vm.PaymentRows.Should().ContainSingle().Which.CanReverse.Should().BeTrue("a manager approves it when the button is pressed");
        vm.Dispose();
    }

    [Fact]
    public async Task Reverse_AsksWhy_ThenSendsThePaymentTheReasonAndTheRowVersion_AndShowsTheOpenBalance()
    {
        var bill = Bill(BillStatus.Finalized, payments: new[] { new PaymentDto { Id = 11, MethodName = "Card", Amount = 300m, CanReverse = true } });
        _dialogs.PromptAsync("Reverse payment", Arg.Any<string>(), "Reverse", Arg.Any<bool>(), Arg.Any<string>()).Returns("  keyed twice ");
        ReversePaymentRequest? sent = null;
        var reversed = bill with
        {
            RowVersion = "AAAAAg==",
            BalanceDue = 630m,
            Payments = new[]
            {
                new PaymentDto { Id = 11, MethodName = "Card", Amount = 300m },
                new PaymentDto { Id = 12, MethodName = "Card", Amount = -300m, IsReversal = true, RefundReason = "keyed twice" },
            },
        };
        _api.ReversePaymentAsync(9, Arg.Do<ReversePaymentRequest>(r => sent = r), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<BillDetailDto>.Ok(reversed));
        var vm = await OpenAsync(bill);

        await vm.ReversePaymentCommand.ExecuteAsync(vm.PaymentRows[0]);

        sent.Should().NotBeNull();
        sent!.PaymentId.Should().Be(11);
        sent.Reason.Should().Be("keyed twice", "the reason is trimmed");
        sent.RowVersion.Should().Be(bill.RowVersion);
        sent.Approval.Should().BeNull("the first attempt carries no approval; a manager is asked only when the server says so");
        vm.PaymentRows.Select(r => r.IsReversal).Should().Equal(false, true);
        vm.BalanceText.Should().Be(Money.Format(630m));
        _notifications.Received(1).Success(Arg.Is<string>(m => m.Contains("Payment reversed")));
        vm.Dispose();
    }

    [Fact]
    public async Task Reverse_WithoutAReason_SendsNothing()
    {
        var bill = Bill(BillStatus.Finalized, payments: new[] { new PaymentDto { Id = 11, MethodName = "Card", Amount = 300m, CanReverse = true } });
        _dialogs.PromptAsync("Reverse payment", Arg.Any<string>(), "Reverse", Arg.Any<bool>(), Arg.Any<string>()).Returns("   ");
        var vm = await OpenAsync(bill);

        await vm.ReversePaymentCommand.ExecuteAsync(vm.PaymentRows[0]);

        await _api.DidNotReceive().ReversePaymentAsync(Arg.Any<int>(), Arg.Any<ReversePaymentRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        vm.Dispose();
    }

    [Fact]
    public async Task Reverse_NeedingApproval_AsksTheManager_AndRetriesWithTheApproval()
    {
        var bill = Bill(BillStatus.Finalized, payments: new[] { new PaymentDto { Id = 11, MethodName = "Card", Amount = 300m, CanReverse = true } });
        _dialogs.PromptAsync("Reverse payment", Arg.Any<string>(), "Reverse", Arg.Any<bool>(), Arg.Any<string>()).Returns("mistake");
        _dialogs.RequestApprovalAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(new ManagerApprovalDto { ApproverUsername = "mgr", ApproverPassword = "x" });
        _api.RequestApprovalTokenAsync(Arg.Any<ApprovalTokenRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<ApprovalTokenResponse>.Ok(new ApprovalTokenResponse { Token = "tok" }));
        var attempts = new List<ReversePaymentRequest>();
        _api.ReversePaymentAsync(9, Arg.Do<ReversePaymentRequest>(attempts.Add), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<BillDetailDto>.Fail(ErrorCodes.ApprovalRequired, "A manager must approve."), ApiResult<BillDetailDto>.Ok(bill with { BalanceDue = 630m }));
        var vm = await OpenAsync(bill);

        await vm.ReversePaymentCommand.ExecuteAsync(vm.PaymentRows[0]);

        attempts.Should().HaveCount(2);
        attempts[0].Approval.Should().BeNull();
        attempts[1].Approval.Should().NotBeNull();
        await _api.Received(1).RequestApprovalTokenAsync(
            Arg.Is<ApprovalTokenRequest>(r => r.ActionType == ApprovalActions.PaymentReverse && r.EntityId == 9), Arg.Any<CancellationToken>());
        vm.Dispose();
    }

    [Theory]
    [InlineData("10%", DiscountType.Percentage, 10)]
    [InlineData("25", DiscountType.FixedAmount, 25)]
    public async Task LineDiscount_ParsesPercentOrAmount_AsksWhy_AndSendsTheLine(string typed, DiscountType type, int value)
    {
        var bill = Bill(BillStatus.Open, items: new[] { Line(31, "Butter Naan", 2, 50m) });
        _dialogs.PromptAsync("Line discount", Arg.Is<string>(m => m.StartsWith("Discount on")), "Apply", Arg.Any<bool>(), Arg.Any<string>()).Returns(typed);
        _dialogs.PromptAsync("Line discount", "Why is this line discounted?", "Apply", Arg.Any<bool>(), Arg.Any<string>()).Returns(" regular guest ");
        SetItemDiscountRequest? sent = null;
        _api.SetItemDiscountAsync(9, Arg.Do<SetItemDiscountRequest>(r => sent = r), Arg.Any<CancellationToken>())
            .Returns(ApiResult<BillDetailDto>.Ok(bill with { GrandTotal = 600m }));
        var vm = await OpenAsync(bill);

        await vm.DiscountLineCommand.ExecuteAsync(vm.Lines[0]);

        sent.Should().NotBeNull();
        sent!.BillItemId.Should().Be(31);
        sent.Type.Should().Be(type);
        sent.Value.Should().Be(value);
        sent.Reason.Should().Be("regular guest");
        sent.RowVersion.Should().Be(bill.RowVersion);
        vm.GrandTotalText.Should().Be(Money.Format(600m));
        vm.Dispose();
    }

    [Fact]
    public async Task LineDiscount_OfZero_RemovesItWithoutAskingForAReason()
    {
        var bill = Bill(BillStatus.Open, items: new[] { Line(31, "Butter Naan", 2, 50m) with { ItemDiscountAmount = 10m, ItemDiscountReason = "regular" } });
        _dialogs.PromptAsync("Line discount", Arg.Is<string>(m => m.StartsWith("Discount on")), "Apply", Arg.Any<bool>(), Arg.Any<string>()).Returns("0");
        _api.SetItemDiscountAsync(9, Arg.Any<SetItemDiscountRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<BillDetailDto>.Ok(bill));
        var vm = await OpenAsync(bill);

        vm.Lines[0].DiscountText.Should().Be($"line discount {Money.Format(10m)} · regular");
        await vm.DiscountLineCommand.ExecuteAsync(vm.Lines[0]);

        await _api.Received(1).SetItemDiscountAsync(9, Arg.Is<SetItemDiscountRequest>(r => r.Value == 0 && r.Reason == null), Arg.Any<CancellationToken>());
        await _dialogs.DidNotReceive().PromptAsync("Line discount", "Why is this line discounted?", Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string>());
        vm.Dispose();
    }

    [Theory]
    [InlineData("150%")]
    [InlineData("abc")]
    [InlineData("-5")]
    public async Task LineDiscount_WithNonsense_SaysSo_AndSendsNothing(string typed)
    {
        var bill = Bill(BillStatus.Open, items: new[] { Line(31, "Butter Naan", 2, 50m) });
        _dialogs.PromptAsync("Line discount", Arg.Any<string>(), "Apply", Arg.Any<bool>(), Arg.Any<string>()).Returns(typed);
        var vm = await OpenAsync(bill);

        await vm.DiscountLineCommand.ExecuteAsync(vm.Lines[0]);

        await _api.DidNotReceive().SetItemDiscountAsync(Arg.Any<int>(), Arg.Any<SetItemDiscountRequest>(), Arg.Any<CancellationToken>());
        _notifications.Received(1).Error(Arg.Is<string>(m => m.Contains("percentage")), Arg.Any<string?>());
        vm.Dispose();
    }

    [Fact]
    public async Task LineDiscount_IsOnlyOfferedWhileTheBillIsOpen_AndTheServerAllowsIt()
    {
        var items = new[] { Line(31, "Butter Naan", 2, 50m) };

        var open = await OpenAsync(Bill(BillStatus.Open, items: items));
        open.CanLineDiscount.Should().BeTrue();
        open.Lines[0].CanDiscount.Should().BeTrue();
        open.Dispose();

        var finalized = await OpenAsync(Bill(BillStatus.Finalized, items: items));
        finalized.CanLineDiscount.Should().BeFalse("after Finalize the invoice lines are frozen");
        finalized.Lines[0].CanDiscount.Should().BeFalse();
        finalized.Dispose();

        var refused = await OpenAsync(Bill(BillStatus.Open, items: items), capabilities: new[] { BillActions.Pay });
        refused.CanLineDiscount.Should().BeFalse("the server's capability list for this bill has no bill.discount");
        refused.Dispose();
    }

    [Fact]
    public async Task Capabilities_DriveThePayButton_AndANullListMeansTheOldOpenBehaviour()
    {
        var bill = Bill(BillStatus.Finalized, balance: 630m);

        var allowed = await OpenAsync(bill, capabilities: new[] { BillActions.Pay });
        allowed.CanPay.Should().BeTrue();
        allowed.Dispose();

        var denied = await OpenAsync(bill, capabilities: new[] { BillActions.Print });
        denied.CanPay.Should().BeFalse("the capability list leaves out bill.pay (no billing.operate)");
        denied.Dispose();

        var unknown = await OpenAsync(bill, capabilities: null);
        unknown.CanPay.Should().BeTrue("an older server sends no list: the buttons stay as they were");
        unknown.Dispose();
    }

    // Phase 14 leftover: the three cashier panes stack below 1104 DIP (first measure included: a width of 0 means "not measured yet", never stacked).
    [Theory]
    [InlineData(0, false)]
    [InlineData(800, true)]
    [InlineData(1103.9, true)]
    [InlineData(1104, false)]
    [InlineData(1500, false)]
    public void TheCashierWorkspace_StacksItsPanes_BelowTheThreshold(double width, bool stacked) =>
        IsStacked(width).Should().Be(stacked);

    private async Task<BillDetailViewModel> OpenAsync(BillDetailDto bill, string[]? capabilities = null, bool sendCapabilities = true)
    {
        _api.GetAsync(bill.Id, Arg.Any<CancellationToken>()).Returns(ApiResult<BillDetailDto>.Ok(bill));
        if (sendCapabilities && capabilities is not null)
        {
            _api.GetCapabilitiesAsync(bill.Id, Arg.Any<CancellationToken>())
                .Returns(ApiResult<CapabilitiesDto>.Ok(new CapabilitiesDto { EntityType = "Bill", EntityId = bill.Id, Actions = capabilities }));
        }
        else
        {
            _api.GetCapabilitiesAsync(bill.Id, Arg.Any<CancellationToken>()).Returns(ApiResult<CapabilitiesDto>.Fail(ErrorCodes.NotFound, "none"));
        }

        var session = Substitute.For<IAuthSession>();
        session.User.Returns(TestData.Login("cashier1", roles: "Cashier").User);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var vm = new BillDetailViewModel(_api, system, new FakeRealtimeClient(), Substitute.For<INavigationService>(), _dialogs, _notifications, session,
            Substitute.For<IDocumentPrinter>());
        await vm.OnNavigatedToAsync(bill.Id);
        return vm;
    }

    private static BillItemDto Line(int id, string name, int quantity, decimal price) => new()
    {
        Id = id, OrderItemId = id, ItemName = name, DisplayName = name, Quantity = quantity, UnitPrice = price, LineSubtotal = quantity * price, LineTotal = quantity * price,
    };

    private static BillDetailDto Bill(BillStatus status, decimal balance = 630m, IReadOnlyList<PaymentDto>? payments = null, IReadOnlyList<BillItemDto>? items = null) => new()
    {
        Id = 9,
        BillNumber = 9,
        InvoiceNumber = status == BillStatus.Open ? null : "INV-202610-000009",
        OrderNumber = 1009,
        TableCode = "T05",
        Status = status,
        PaymentStatus = PaymentStatus.Pending,
        Subtotal = 600m,
        TaxAmount = 30m,
        GrandTotal = 630m,
        BalanceDue = balance,
        IsClaimedByMe = true,
        ClaimedByDevice = "BILLING-01",
        RowVersion = "AAAAAQ==",
        RequestedAtUtc = DateTime.UtcNow,
        Payments = payments ?? Array.Empty<PaymentDto>(),
        Items = items ?? Array.Empty<BillItemDto>(),
    };
}
