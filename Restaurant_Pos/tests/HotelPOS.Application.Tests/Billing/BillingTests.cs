using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Billing.Queries;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Application.Features.Menu.Commands;
using HotelPOS.Application.Features.Menu.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Application.Tests.Billing;

public class BillingTests : DatabaseTestBase
{
    private static readonly Guid CounterOne = Guid.NewGuid();
    private static readonly Guid CounterTwo = Guid.NewGuid();

    public BillingTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task RequestBill_SnapshotsTheLines_LocksTheOrder_AndTellsTheCounter()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 2), Line(s.Naan, 4));
        Realtime.Reset();

        var bill = await SendAsync(new RequestBillCommand(order.Id));

        bill.Value.Items.Select(i => (i.ItemName, i.Quantity, i.LineSubtotal)).Should().Equal(("Chicken Biryani", 2, 500m), ("Butter Naan", 4, 100m));
        bill.Value.Subtotal.Should().Be(600m);
        bill.Value.TaxAmount.Should().Be(30m);
        bill.Value.TaxBreakup.Select(t => (t.Label, t.TaxAmount)).Should().Equal(("CGST 2.5%", 15m), ("SGST 2.5%", 15m));
        bill.Value.GrandTotal.Should().Be(630m);
        bill.Value.Status.Should().Be(BillStatus.Open);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.BillRequested);
        (await TableStatusAsync(s.Tables[0])).Should().Be(TableStatus.Billing);
        var requested = Realtime.Events.Single(e => e.EventName == HubEvents.BillRequested);
        requested.Audience.Permissions.Should().Contain(Permissions.BillingOperate); // Phase 12 (SEC-003): audiences are permissions
        ((BillRequestedEvent)requested.Payload).GrandTotal.Should().Be(630m);

        var append = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }));
        append.Error!.Code.Should().Be(ErrorCodes.WithdrawBillFirst);
        var again = await SendAsync(new RequestBillCommand(order.Id));
        again.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        (await SendAsync(new GetOrderQuery(order.Id))).Value.Bill!.Id.Should().Be(bill.Value.Id);
    }

    [Fact]
    public async Task RequestBill_BeforeTheFoodIsReady_NeedsTheSetting()
    {
        var s = await SetupAsync(allowBillBeforeReady: false);
        var order = await SendAsync(s, s.Tables[0], Line(s.Biryani, 1));

        var early = await SendAsync(new RequestBillCommand(order.Id));
        await SetSettingAsync(SettingKeys.AllowBillBeforeReady, "true");
        var allowed = await SendAsync(new RequestBillCommand(order.Id));

        early.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        allowed.IsSuccess.Should().BeTrue(allowed.Error?.Message);
    }

    [Fact]
    public async Task Claim_BlocksTheOtherCounter_UntilItExpires_AndAManagerCanOverride()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);

        AsCashier(s, CounterOne);
        (await SendAsync(new ClaimBillCommand(bill.Id, new ClaimBillRequest()))).Value.IsClaimedByMe.Should().BeTrue();
        AsCashier(s, CounterTwo, s.CashierTwo);
        var blocked = await SendAsync(new ClaimBillCommand(bill.Id, new ClaimBillRequest()));
        var blockedPayment = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, 630m), Guid.NewGuid()));
        var pending = (await SendAsync(new ListPendingBillsQuery())).Value;

        blocked.Error!.Code.Should().Be(ErrorCodes.BillClaimed);
        blocked.Error.Message.Should().Contain("cashier1");
        blockedPayment.Error!.Code.Should().Be(ErrorCodes.BillClaimed);
        pending.Single().ClaimedByUser.Should().Be("cashier1");

        CurrentUser.SignIn(s.Manager, "managerx", Roles.Manager);
        CurrentUser.DeviceId = CounterTwo;
        (await SendAsync(new ClaimBillCommand(bill.Id, new ClaimBillRequest { Override = true }))).IsSuccess.Should().BeTrue();
        (await AuditCountAsync("Bill.ClaimOverridden")).Should().Be(1);

        Clock.Advance(TimeSpan.FromMinutes(6));
        AsCashier(s, CounterOne);
        (await SendAsync(new ClaimBillCommand(bill.Id, new ClaimBillRequest()))).IsSuccess.Should().BeTrue("an expired claim is ignored");
    }

    [Fact]
    public async Task ExpiredClaims_AreReleasedByTheCleanup()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);
        AsCashier(s, CounterOne);
        await SendAsync(new ClaimBillCommand(bill.Id, new ClaimBillRequest()));
        Realtime.Reset();

        Clock.Advance(TimeSpan.FromMinutes(5));
        var released = (await SendAsync(new ReleaseExpiredBillClaimsCommand())).Value;

        released.Should().Be(1);
        Realtime.Events.Should().ContainSingle(e => e.EventName == HubEvents.BillUpdated)
            .Which.Payload.Should().BeOfType<BillUpdatedEvent>().Which.ChangeType.Should().Be(BillChangeTypes.Released);
    }

    [Fact]
    public async Task Discount_AboveTheCashierLimit_NeedsAValidManagerApproval()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);
        AsCashier(s, CounterOne);

        var small = await SendAsync(new ApplyBillDiscountCommand(bill.Id, Manual(bill.RowVersion, 10m)));
        small.Value.DiscountAmount.Should().Be(60m);
        small.Value.DiscountApprovedBy.Should().BeNull();

        var missing = await SendAsync(new ApplyBillDiscountCommand(bill.Id, Manual(small.Value.RowVersion, 15m)));
        var wrong = await SendAsync(new ApplyBillDiscountCommand(bill.Id, Manual(small.Value.RowVersion, 15m, "managerx", "wrong")));
        var notAManager = await SendAsync(new ApplyBillDiscountCommand(bill.Id, Manual(small.Value.RowVersion, 15m, "cashier2", "secret1")));
        var approved = await SendAsync(new ApplyBillDiscountCommand(bill.Id, Manual(small.Value.RowVersion, 15m, "managerx", "secret1")));

        missing.Error!.Code.Should().Be(ErrorCodes.ApprovalRequired);
        wrong.Error!.Code.Should().Be(ErrorCodes.ApprovalInvalid);
        notAManager.Error!.Code.Should().Be(ErrorCodes.ApprovalInvalid);
        approved.Value.DiscountAmount.Should().Be(90m);
        approved.Value.TaxAmount.Should().Be(25.5m);
        approved.Value.GrandTotal.Should().Be(536m);
        approved.Value.RoundOff.Should().Be(0.5m);
        approved.Value.DiscountApprovedBy.Should().Be("managerx");
        (await AuditCountAsync("Approval.Rejected")).Should().Be(2);
        (await AuditCountAsync("Bill.DiscountApplied")).Should().Be(2);
    }

    [Fact]
    public async Task PredefinedDiscounts_FollowTheirOwnApprovalFlag()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);
        CurrentUser.SignIn(s.Admin, "admin", Roles.Admin);
        var staff = await SendAsync(new CreateDiscountCommand(new SaveDiscountRequest { Name = "Staff", Type = DiscountType.Percentage, Value = 50m, RequiresApproval = true }));
        var loyalty = await SendAsync(new CreateDiscountCommand(new SaveDiscountRequest { Name = "Loyalty", Type = DiscountType.FixedAmount, Value = 60m })); // Phase 10 (BIL-005): 60 is under the 10 % cashier cap of 630
        var bigLoyalty = await SendAsync(new CreateDiscountCommand(new SaveDiscountRequest { Name = "Big loyalty", Type = DiscountType.FixedAmount, Value = 100m }));
        AsCashier(s, CounterOne);

        var needsApproval = await SendAsync(new ApplyBillDiscountCommand(bill.Id, new ApplyDiscountRequest { DiscountId = staff.Value.Id, RowVersion = bill.RowVersion }));
        var applied = await SendAsync(new ApplyBillDiscountCommand(bill.Id, new ApplyDiscountRequest { DiscountId = loyalty.Value.Id, RowVersion = bill.RowVersion }));
        var cleared = await SendAsync(new ClearBillDiscountCommand(bill.Id, applied.Value.RowVersion));
        var aboveCap = await SendAsync(new ApplyBillDiscountCommand(bill.Id, new ApplyDiscountRequest { DiscountId = bigLoyalty.Value.Id, RowVersion = cleared.Value.RowVersion }));

        needsApproval.Error!.Code.Should().Be(ErrorCodes.ApprovalRequired);
        applied.Value.DiscountName.Should().Be("Loyalty");
        applied.Value.DiscountAmount.Should().Be(60m);
        aboveCap.Error!.Code.Should().Be(ErrorCodes.ApprovalRequired, "a preset above the cashier cap needs a manager like a typed discount");
        cleared.Value.DiscountAmount.Should().Be(0m);
        cleared.Value.GrandTotal.Should().Be(630m);
    }

    [Fact]
    public async Task Finalize_GivesGapFreeInvoiceNumbers_UnderParallelFinalisations()
    {
        var s = await SetupAsync(tableCount: 20);
        var bills = new List<BillDetailDto>();
        foreach (var table in s.Tables)
        {
            bills.Add(await BillAsync(s, table, Line(s.Naan, 1)));
        }

        AsCashier(s, CounterOne);
        var results = await Task.WhenAll(bills.Select(b => SendAsync(new FinalizeBillCommand(b.Id, new BillActionRequest { RowVersion = b.RowVersion }))));

        results.Should().OnlyContain(r => r.IsSuccess);
        var period = TimeZoneInfo.ConvertTimeFromUtc(Clock.UtcNow, TimeZoneInfo.Local).ToString("yyyyMM");
        results.Select(r => r.Value.InvoiceNumber).Should().BeEquivalentTo(Enumerable.Range(1, 20).Select(n => $"INV-{period}-{n:000000}"));
        (await QueryAsync(db => db.Orders.CountAsync(o => o.Status == OrderStatus.Billed))).Should().Be(20);
        (await AuditCountAsync("Bill.Finalized")).Should().Be(20);
    }

    [Fact]
    public async Task SplitPayment_SettlesAtTheTotal_ClosesTheOrder_AndReleasesTheTable()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 2), Line(s.Naan, 4));
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        AsCashier(s, CounterOne);
        Realtime.Reset();

        var cash = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, 400m, tendered: 500m), Guid.NewGuid()));
        cash.Value.InvoiceNumber.Should().NotBeNull("the first payment finalizes the bill");
        cash.Value.PaymentStatus.Should().Be(PaymentStatus.PartiallyPaid);
        cash.Value.Payments.Single().ChangeAmount.Should().Be(100m);
        cash.Value.BalanceDue.Should().Be(230m);
        var overpaid = await SendAsync(new AddPaymentCommand(bill.Id, Upi(cash.Value.RowVersion, 231m), Guid.NewGuid()));
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Upi(cash.Value.RowVersion, 230m), Guid.NewGuid()));

        overpaid.Error!.Code.Should().Be(ErrorCodes.PaymentExceedsBalance);
        paid.Value.Status.Should().Be(BillStatus.Settled);
        paid.Value.PaymentStatus.Should().Be(PaymentStatus.Paid);
        paid.Value.PaidAmount.Should().Be(630m);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Completed);
        // Paying is not leaving (BD-01): the party's chairs stay taken until it departs, then the table is free.
        (await SendAsAdminAsync(new MarkGroupDepartedCommand(order.Id))).IsSuccess.Should().BeTrue();
        (await TableStatusAsync(s.Tables[0])).Should().Be(TableStatus.Available);
        (await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == order.Id).Select(k => k.Status).ToListAsync()))
            .Should().OnlyContain(st => st == KitchenOrderStatus.Completed);
        Realtime.Events.Single(e => e.EventName == HubEvents.PaymentCompleted).Audience.Permissions.Should().Contain(Permissions.OrdersCreate); // Phase 12 (SEC-003)
        Realtime.Events.Should().Contain(e => e.EventName == HubEvents.TableStatusChanged);
        (await AuditCountAsync("Payment.Received")).Should().Be(2);
        (await AuditCountAsync("Bill.Settled")).Should().Be(1);
        (await QueryAsync(db => db.AuditLogs.Where(a => a.Action == "Payment.Received").Select(a => a.NewValues!).ToListAsync()))
            .Should().Contain(v => v.Contains("****4455"));
    }

    [Fact]
    public async Task WithoutAutoClose_TheOrderStaysPaidUntilClosed()
    {
        var s = await SetupAsync();
        await SetSettingAsync(SettingKeys.AutoCloseOnFullPayment, "false");
        var bill = await BillAsync(s, s.Tables[0]);
        AsCashier(s, CounterOne);

        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, 630m), Guid.NewGuid()));
        (await OrderStatusAsync(paid.Value.OrderId)).Should().Be(OrderStatus.Paid);
        // Paying is not leaving (BD-01): the party's chairs stay taken until it departs, then the table is free.
        (await SendAsAdminAsync(new MarkGroupDepartedCommand(paid.Value.OrderId))).IsSuccess.Should().BeTrue();
        (await TableStatusAsync(s.Tables[0])).Should().Be(TableStatus.Available);
        await SendAsync(new CloseBillCommand(bill.Id));

        (await OrderStatusAsync(paid.Value.OrderId)).Should().Be(OrderStatus.Completed);
    }

    [Fact]
    public async Task APaymentRetriedWithTheSameKey_IsRecordedOnce()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);
        AsCashier(s, CounterOne);
        var key = Guid.NewGuid();

        var first = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, 100m), key));
        var retry = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, 100m), key));

        first.IsSuccess.Should().BeTrue();
        retry.Value.Payments.Should().ContainSingle();
        retry.Value.PaidAmount.Should().Be(100m);
    }

    [Fact]
    public async Task ARejectedPayment_TellsOnlyThePayingDevice_AndASuccessfulOneDoesNot()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);
        AsCashier(s, CounterOne);
        Realtime.Reset();

        var stale = await SendAsync(new AddPaymentCommand(bill.Id, Upi(bill.RowVersion + "x", 100m), Guid.NewGuid()));
        var noMethod = await SendAsync(new AddPaymentCommand(bill.Id, new AddPaymentRequest { PaymentMethodId = 9999, Amount = 100m, RowVersion = bill.RowVersion }, Guid.NewGuid()));
        var tooMuch = await SendAsync(new AddPaymentCommand(bill.Id, Upi(bill.RowVersion, 99999m), Guid.NewGuid()));

        stale.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        noMethod.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        var failures = Realtime.Events.Where(e => e.EventName == HubEvents.PaymentFailed).ToList();
        failures.Should().HaveCount(2, "only validation and concurrency rejections are announced");
        failures.Should().OnlyContain(e => e.Audience.DeviceIds.SequenceEqual(new[] { CounterOne }) && e.Audience.Roles.Count == 0 && !e.Audience.Everyone);
        failures.Select(e => ((PaymentFailedEvent)e.Payload).Code).Should().Equal(ErrorCodes.ConcurrencyConflict, ErrorCodes.ValidationError);
        ((PaymentFailedEvent)failures[0].Payload).BillId.Should().Be(bill.Id);
        tooMuch.IsFailure.Should().BeTrue();

        Realtime.Reset();
        (await SendAsync(new AddPaymentCommand(bill.Id, Upi(bill.RowVersion, 630m), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        Realtime.Events.Should().NotContain(e => e.EventName == HubEvents.PaymentFailed);
    }

    [Fact]
    public async Task TwoPaymentsAtOnce_OneWins_TheOtherGetsAConflict()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);
        AsCashier(s, CounterOne);
        var finalized = (await SendAsync(new FinalizeBillCommand(bill.Id, new BillActionRequest { RowVersion = bill.RowVersion }))).Value;

        var results = await Task.WhenAll(
            SendAsync(new AddPaymentCommand(bill.Id, Upi(finalized.RowVersion, 630m), Guid.NewGuid())),
            SendAsync(new AddPaymentCommand(bill.Id, Upi(finalized.RowVersion, 630m), Guid.NewGuid())));

        results.Count(r => r.IsSuccess).Should().Be(1);
        results.Single(r => r.IsFailure).Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        (await QueryAsync(db => db.Payments.CountAsync())).Should().Be(1);
    }

    // PX-BILLING (audit 3): the test above failed once under machine load with a loser that was NOT a concurrency conflict.
    // Root cause: a bill command read the bill and its order in two statements without a lock (READ COMMITTED), so the
    // winner could commit in between; the loser then held a bill that still matched its row version but an order that was
    // already Paid, and settling it threw "invalid state" before the row-version check of the save could say "conflict".
    // Many bills paid three times at once, half of them still open (finalize + invoice number in the same command), widen
    // that window: every bill gets exactly one payment and one invoice number, and every loser gets a plain conflict.
    [Fact]
    public async Task ParallelPayments_OnManyBills_NeverDoubleCharge_AndEveryLoserGetsAConflict()
    {
        var s = await SetupAsync(tableCount: 8);
        var bills = new List<BillDetailDto>();
        foreach (var table in s.Tables)
        {
            bills.Add(await BillAsync(s, table));
        }

        AsCashier(s, CounterOne);
        for (var i = 0; i < bills.Count; i += 2)
        {
            bills[i] = (await SendAsync(new FinalizeBillCommand(bills[i].Id, new BillActionRequest { RowVersion = bills[i].RowVersion }))).Value;
        }

        var attempts = bills.SelectMany(b => Enumerable.Range(0, 3).Select(_ => (b.Id, Task: SendAsync(new AddPaymentCommand(b.Id, Upi(b.RowVersion, 630m), Guid.NewGuid()))))).ToList();
        await Task.WhenAll(attempts.Select(a => a.Task));

        foreach (var group in attempts.GroupBy(a => a.Id))
        {
            var results = group.Select(a => a.Task.Result).ToList();
            results.Count(r => r.IsSuccess).Should().Be(1, $"bill {group.Key} is paid once");
            results.Where(r => r.IsFailure).Select(r => r.Error!.Code).Should().OnlyContain(c => c == ErrorCodes.ConcurrencyConflict,
                string.Join(", ", results.Where(r => r.IsFailure).Select(r => $"{r.Error!.Code}: {r.Error.Message}")));
        }

        var ids = bills.Select(b => b.Id).ToList();
        (await QueryAsync(db => db.Payments.CountAsync(p => ids.Contains(p.BillId)))).Should().Be(bills.Count, "no double payment");
        var invoices = await QueryAsync(db => db.Bills.Where(b => ids.Contains(b.Id)).Select(b => b.InvoiceNumber).ToListAsync());
        invoices.Should().OnlyHaveUniqueItems().And.NotContainNulls().And.HaveCount(bills.Count, "no double invoice");
        (await QueryAsync(db => db.Bills.CountAsync(b => ids.Contains(b.Id) && b.Status == BillStatus.Settled))).Should().Be(bills.Count);
    }

    [Fact]
    public async Task AFailureAfterThePaymentInsert_RollsBackBillOrderTableAndInvoiceNumber()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);
        AsCashier(s, CounterOne);
        await QueryAsync(db => db.Database.ExecuteSqlRawAsync("""
            CREATE OR REPLACE FUNCTION test_fail_payment() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'injected failure'; END $$;
            CREATE TRIGGER test_fail_payment AFTER INSERT ON "Payments" FOR EACH ROW EXECUTE FUNCTION test_fail_payment();
            """));
        try
        {
            var act = () => SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, 630m), Guid.NewGuid()));
            await act.Should().ThrowAsync<DbUpdateException>();
        }
        finally
        {
            await QueryAsync(db => db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS test_fail_payment ON "Payments";
                DROP FUNCTION IF EXISTS test_fail_payment();
                """));
        }

        var after = (await SendAsync(new GetBillQuery(bill.Id))).Value;
        after.Status.Should().Be(BillStatus.Open);
        after.InvoiceNumber.Should().BeNull();
        after.Payments.Should().BeEmpty();
        (await OrderStatusAsync(after.OrderId)).Should().Be(OrderStatus.BillRequested);
        (await TableStatusAsync(s.Tables[0])).Should().Be(TableStatus.Billing);
        (await QueryAsync(db => db.InvoiceCounters.CountAsync())).Should().Be(0);
        (await AuditCountAsync("Payment.Received")).Should().Be(0);

        var retried = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, 630m), Guid.NewGuid()));
        retried.Value.InvoiceNumber.Should().EndWith("-000001");
    }

    [Fact]
    public async Task Reopen_LetsTheWaiterAddItems_AndTheNextBillGetsANewInvoiceNumber()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        AsCashier(s, CounterOne);
        var finalized = (await SendAsync(new FinalizeBillCommand(bill.Id, new BillActionRequest { RowVersion = bill.RowVersion }))).Value;

        // Phase 10 (BIL-003): reopening a Finalized bill needs a reason before anything else.
        var withoutReason = await SendAsync(new ReopenBillCommand(bill.Id, new ReopenBillRequest { RowVersion = finalized.RowVersion }));
        withoutReason.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        var withoutApproval = await SendAsync(new ReopenBillCommand(bill.Id, new ReopenBillRequest { RowVersion = finalized.RowVersion, Reason = "Dessert added" }));
        var reopened = await SendAsync(new ReopenBillCommand(bill.Id, new ReopenBillRequest
        {
            RowVersion = finalized.RowVersion,
            Reason = "Dessert added",
            Approval = new ManagerApprovalDto { ApproverUsername = "managerx", ApproverPassword = "secret1" },
        }));

        withoutApproval.Error!.Code.Should().Be(ErrorCodes.ApprovalRequired);
        reopened.Value.Status.Should().Be(BillStatus.Voided);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Served);
        (await TableStatusAsync(s.Tables[0])).Should().Be(TableStatus.Occupied);

        AsWaiter(s);
        var appended = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }));
        appended.IsSuccess.Should().BeTrue(appended.Error?.Message);
        await ServeAllAsync(s, order.Id);
        var second = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        AsCashier(s, CounterOne);
        var secondFinal = (await SendAsync(new FinalizeBillCommand(second.Id, new BillActionRequest { RowVersion = second.RowVersion }))).Value;

        second.BillNumber.Should().BeGreaterThan(bill.BillNumber);
        second.Subtotal.Should().Be(300m);
        secondFinal.InvoiceNumber.Should().NotBe(finalized.InvoiceNumber).And.EndWith("-000002");
        (await QueryAsync(db => db.AuditLogs.Where(a => a.Action == "Bill.Reopened").Select(a => a.NewValues!).SingleAsync()))
            .Should().Contain(finalized.InvoiceNumber!);
    }

    [Fact]
    public async Task Void_NeedsAManager_CancelsTheOrder_AndReleasesTheTable()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);
        AsCashier(s, CounterOne);
        var finalized = (await SendAsync(new FinalizeBillCommand(bill.Id, new BillActionRequest { RowVersion = bill.RowVersion }))).Value;

        var cashierAlone = await SendAsync(new VoidBillCommand(bill.Id, new VoidBillRequest { RowVersion = finalized.RowVersion, Reason = "Walked out" }));
        CurrentUser.SignIn(s.Manager, "managerx", Roles.Manager);
        CurrentUser.DeviceId = CounterOne;
        var voided = await SendAsync(new VoidBillCommand(bill.Id, new VoidBillRequest { RowVersion = finalized.RowVersion, Reason = "Walked out" }));

        cashierAlone.Error!.Code.Should().Be(ErrorCodes.ApprovalRequired);
        voided.Value.Status.Should().Be(BillStatus.Voided);
        voided.Value.PaymentStatus.Should().Be(PaymentStatus.Cancelled);
        (await OrderStatusAsync(voided.Value.OrderId)).Should().Be(OrderStatus.Cancelled);
        (await TableStatusAsync(s.Tables[0])).Should().Be(TableStatus.Available);
        (await SendAsync(new ListPendingBillsQuery())).Value.Should().BeEmpty();
        (await SendAsync(new ListClosedBillsQuery(new ClosedBillQuery()))).Value.Should().ContainSingle(x => x.Status == BillStatus.Voided);
    }

    [Fact]
    public async Task Void_WithAWrongApproverPassword_LeavesTheBill_ButTheRejectionAndTheFailedAttemptStayOnRecord()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);
        AsCashier(s, CounterOne);
        var finalized = (await SendAsync(new FinalizeBillCommand(bill.Id, new BillActionRequest { RowVersion = bill.RowVersion }))).Value;

        var rejected = await SendAsync(new VoidBillCommand(bill.Id, new VoidBillRequest
        {
            RowVersion = finalized.RowVersion,
            Reason = "Walked out",
            Approval = new ManagerApprovalDto { ApproverUsername = "managerx", ApproverPassword = "wrong" },
        }));

        rejected.Error!.Code.Should().Be(ErrorCodes.ApprovalInvalid);
        (await SendAsync(new GetBillQuery(bill.Id))).Value.Status.Should().Be(BillStatus.Finalized);
        (await AuditCountAsync(Common.AuditActions.ApprovalRejected)).Should().Be(1);
        // Phase 12 (SEC-006): a wrong approval password is counted towards the approval pause only, never the approver's login.
        (await AuditCountAsync(Common.AuditActions.LoginFailed)).Should().Be(0);
        (await QueryAsync(db => db.Users.Where(u => u.Id == s.Manager).Select(u => u.FailedLoginCount).SingleAsync())).Should().Be(0);
    }

    [Fact]
    public async Task Refund_WithApproval_AddsANegativePayment_AndAFullRefundMarksTheBill()
    {
        var s = await SetupAsync();
        // The food is cooked and served before the bill: paying no longer pretends uncooked food was served (BIL-001),
        // so the order only closes once the kitchen is done.
        var served = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 2), Line(s.Naan, 4));
        var bill = (await SendAsync(new RequestBillCommand(served.Id))).Value;
        AsCashier(s, CounterOne);
        var cash = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, 400m), Guid.NewGuid()))).Value;
        var settled = (await SendAsync(new AddPaymentCommand(bill.Id, Upi(cash.RowVersion, 230m), Guid.NewGuid()))).Value;
        var cashPayment = settled.Payments.Single(p => p.MethodCode == "CASH");
        var approval = new ManagerApprovalDto { ApproverUsername = "managerx", ApproverPassword = "secret1" };

        var noApproval = await SendAsync(new RefundPaymentCommand(bill.Id, Refund(settled.RowVersion, cashPayment.Id, 100m, null), Guid.NewGuid()));
        var partial = await SendAsync(new RefundPaymentCommand(bill.Id, Refund(settled.RowVersion, cashPayment.Id, 100m, approval), Guid.NewGuid()));
        var tooMuch = await SendAsync(new RefundPaymentCommand(bill.Id, Refund(partial.Value.RowVersion, cashPayment.Id, 301m, approval), Guid.NewGuid()));

        noApproval.Error!.Code.Should().Be(ErrorCodes.ApprovalRequired);
        partial.Value.RefundedAmount.Should().Be(100m);
        partial.Value.Payments.Single(p => p.RefundOfPaymentId == cashPayment.Id).Amount.Should().Be(-100m);
        partial.Value.Payments.Single(p => p.Id == cashPayment.Id).RefundableAmount.Should().Be(300m);
        tooMuch.Error!.Code.Should().Be(ErrorCodes.BusinessRule);

        var rest = await SendAsync(new RefundPaymentCommand(bill.Id, Refund(partial.Value.RowVersion, cashPayment.Id, 300m, approval), Guid.NewGuid()));
        var upi = rest.Value.Payments.Single(p => p.MethodCode == "UPI");
        var all = await SendAsync(new RefundPaymentCommand(bill.Id, Refund(rest.Value.RowVersion, upi.Id, 230m, approval), Guid.NewGuid()));

        all.Value.PaymentStatus.Should().Be(PaymentStatus.Refunded);
        all.Value.Status.Should().Be(BillStatus.Settled);
        (await OrderStatusAsync(all.Value.OrderId)).Should().Be(OrderStatus.Completed);
        // Paying is not leaving (BD-01): the party's chairs stay taken until it departs, then the table is free.
        (await SendAsAdminAsync(new MarkGroupDepartedCommand(all.Value.OrderId))).IsSuccess.Should().BeTrue();
        (await TableStatusAsync(s.Tables[0])).Should().Be(TableStatus.Available);
        (await AuditCountAsync("Payment.Refunded")).Should().Be(3);
    }

    [Fact]
    public async Task ClosedBills_CanBeSearchedByTableInvoiceOrOrderNumber()
    {
        var s = await SetupAsync(tableCount: 2);
        var first = await BillAsync(s, s.Tables[0]);
        var second = await BillAsync(s, s.Tables[1], Line(s.Naan, 2));
        AsCashier(s, CounterOne);
        var paidFirst = (await SendAsync(new AddPaymentCommand(first.Id, Cash(first.RowVersion, 630m), Guid.NewGuid()))).Value;
        await SendAsync(new AddPaymentCommand(second.Id, Cash(second.RowVersion, 53m), Guid.NewGuid()));

        (await SendAsync(new ListClosedBillsQuery(new ClosedBillQuery()))).Value.Should().HaveCount(2);
        (await SendAsync(new ListClosedBillsQuery(new ClosedBillQuery { Search = "t02" }))).Value.Single().Id.Should().Be(second.Id);
        (await SendAsync(new ListClosedBillsQuery(new ClosedBillQuery { Search = paidFirst.InvoiceNumber![^6..] }))).Value.Single().Id.Should().Be(first.Id);
        (await SendAsync(new ListClosedBillsQuery(new ClosedBillQuery { Search = first.OrderNumber.ToString() }))).Value.Single().Id.Should().Be(first.Id);
        (await SendAsync(new ListClosedBillsQuery(new ClosedBillQuery { Date = DateOnly.FromDateTime(Clock.UtcNow).AddDays(-3) }))).Value.Should().BeEmpty();
    }

    [Fact]
    public async Task Waiters_SeeOnlyTheirOwnBills()
    {
        var s = await SetupAsync();
        var bill = await BillAsync(s, s.Tables[0]);

        AsWaiter(s);
        (await SendAsync(new GetBillQuery(bill.Id))).IsSuccess.Should().BeTrue();
        CurrentUser.SignIn(s.WaiterTwo, "waiter2", Roles.Waiter);
        (await SendAsync(new GetBillQuery(bill.Id))).Error!.Code.Should().Be(ErrorCodes.Forbidden);
    }

    [Fact]
    public async Task AWaiter_CannotRequestTheBillOfAnotherWaitersOrder_ButTheOwnerAndAManagerCan()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));

        CurrentUser.SignIn(s.WaiterTwo, "waiter2", Roles.Waiter);
        var byOtherWaiter = await SendAsync(new RequestBillCommand(order.Id));
        (await OrderStatusAsync(order.Id)).Should().NotBe(OrderStatus.BillRequested);

        CurrentUser.SignIn(s.Manager, "managerx", Roles.Manager);
        var byManager = await SendAsync(new RequestBillCommand(order.Id));

        byOtherWaiter.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        byManager.IsSuccess.Should().BeTrue(byManager.Error?.Message);
    }

    // ---- Phase 6 Task 4: adding items by order state (AO3, ORD-008) ----

    [Fact]
    public async Task AppendWhileBillRequested_IsRefusedWithWithdrawHint()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));
        (await SendAsync(new RequestBillCommand(order.Id))).IsSuccess.Should().BeTrue();

        var refused = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }, Guid.NewGuid()));

        refused.Error!.Code.Should().Be(ErrorCodes.WithdrawBillFirst);
        refused.Error.Message.Should().Contain("Withdraw");
        var conflict = refused.Error.Data.Should().BeOfType<AppendConflictDto>().Subject;
        conflict.Reason.Should().Be(AppendConflictReasons.BillRequested);
        conflict.CurrentItemsCount.Should().Be(1);
        (await SendAsync(new GetOrderQuery(order.Id))).Value.Items.Should().ContainSingle("nothing was added");
    }

    [Fact]
    public async Task WithdrawThenAppend_CreatesNextBatch_AndTheRebillCoversTheNewItems()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));
        var first = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        AsWaiter(s);
        var version = (await SendAsync(new GetOrderQuery(order.Id))).Value.RowVersion;
        Realtime.Reset();

        var withdrawn = await SendAsync(new WithdrawBillRequestCommand(order.Id, "Guests want coffee", version));

        withdrawn.IsSuccess.Should().BeTrue(withdrawn.Error?.Message);
        withdrawn.Value.Status.Should().Be(OrderStatus.Served);
        (await SendAsync(new GetBillQuery(first.Id))).Value.Status.Should().Be(BillStatus.Voided);
        (await TableStatusAsync(s.Tables[0])).Should().Be(TableStatus.Occupied);
        (await QueryAsync(db => db.Chairs.Where(c => c.TableId == s.Tables[0] && c.IsActive).Select(c => c.Status).ToListAsync()))
            .Should().NotContain(ChairStatus.AwaitingBill, "the chairs are ordering again");
        Realtime.Events.Should().Contain(e => e.EventName == HubEvents.BillUpdated);
        (await AuditCountAsync(Common.AuditActions.OrderBillWithdrawn)).Should().Be(1);

        var appended = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, Guid.NewGuid()));
        appended.IsSuccess.Should().BeTrue(appended.Error?.Message);
        appended.Value.Items.Select(i => i.BatchNumber).Should().Equal(1, 2);
        await ServeAllAsync(s, order.Id);
        var second = await SendAsync(new RequestBillCommand(order.Id));

        second.IsSuccess.Should().BeTrue(second.Error?.Message);
        second.Value.Subtotal.Should().Be(250m + 2 * 25m);
        second.Value.Items.Should().HaveCount(2);
    }

    [Fact]
    public async Task Withdraw_IsRefusedForAnotherWaiter_ForAStaleVersion_ForAnOrderWithoutARequest_AndForAFinalizedInvoice()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));
        var notRequested = await SendAsync(new WithdrawBillRequestCommand(order.Id, "Changed my mind", (await SendAsync(new GetOrderQuery(order.Id))).Value.RowVersion));
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        var version = (await SendAsync(new GetOrderQuery(order.Id))).Value.RowVersion;

        CurrentUser.SignIn(s.WaiterTwo, "waiter2", Roles.Waiter);
        var other = await SendAsync(new WithdrawBillRequestCommand(order.Id, "Not my table", version));
        AsWaiter(s);
        var stale = await SendAsync(new WithdrawBillRequestCommand(order.Id, "Late", "AAAAAQ=="));
        var noReason = await SendAsync(new WithdrawBillRequestCommand(order.Id, "  ", version));
        AsCashier(s, CounterOne);
        (await SendAsync(new FinalizeBillCommand(bill.Id, new BillActionRequest { RowVersion = bill.RowVersion }))).IsSuccess.Should().BeTrue();
        AsWaiter(s);
        var invoiced = await SendAsync(new WithdrawBillRequestCommand(order.Id, "Too late", (await SendAsync(new GetOrderQuery(order.Id))).Value.RowVersion));

        notRequested.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        other.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        stale.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        noReason.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        invoiced.Error!.Code.Should().Be(ErrorCodes.InvoiceFinalized, "an issued invoice is reopened by the counter with a manager's approval, not withdrawn");
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Billed);
    }

    [Fact]
    public async Task Withdraw_WhenTheCashierHasTheBill_IsBlockedForTheWaiter_AllowedForTheClaimingCashierAndAManager()
    {
        var s = await SetupAsync(tableCount: 2);
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        AsCashier(s, CounterOne);
        (await SendAsync(new ClaimBillCommand(bill.Id, new ClaimBillRequest()))).IsSuccess.Should().BeTrue();
        AsWaiter(s);

        var byWaiter = await SendAsync(new WithdrawBillRequestCommand(order.Id, "Coffee", (await SendAsync(new GetOrderQuery(order.Id))).Value.RowVersion));
        AsCashier(s, CounterTwo, s.CashierTwo);
        var byOtherCounter = await SendAsync(new WithdrawBillRequestCommand(order.Id, "Coffee", (await SendAsync(new GetOrderQuery(order.Id))).Value.RowVersion));
        AsCashier(s, CounterOne);
        var byClaimingCashier = await SendAsync(new WithdrawBillRequestCommand(order.Id, "Coffee", (await SendAsync(new GetOrderQuery(order.Id))).Value.RowVersion));

        byWaiter.Error!.Code.Should().Be(ErrorCodes.BillClaimed);
        byOtherCounter.Error!.Code.Should().Be(ErrorCodes.BillClaimed);
        byClaimingCashier.IsSuccess.Should().BeTrue(byClaimingCashier.Error?.Message);

        // A manager takes a bill another counter has claimed and withdraws it.
        AsWaiter(s);
        var second = await ServedOrderAsync(s, s.Tables[1], Line(s.Naan, 1));
        var secondBill = (await SendAsync(new RequestBillCommand(second.Id))).Value;
        AsCashier(s, CounterOne);
        (await SendAsync(new ClaimBillCommand(secondBill.Id, new ClaimBillRequest()))).IsSuccess.Should().BeTrue();
        CurrentUser.SignIn(s.Manager, "managerx", Roles.Manager);
        var byManager = await SendAsync(new WithdrawBillRequestCommand(second.Id, "Coffee", (await SendAsync(new GetOrderQuery(second.Id))).Value.RowVersion));
        byManager.IsSuccess.Should().BeTrue(byManager.Error?.Message);
    }

    [Fact]
    public async Task AppendAfterTheInvoiceIsFinalized_IsRefusedWithInvoiceFinalized()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        AsCashier(s, CounterOne);
        (await SendAsync(new FinalizeBillCommand(bill.Id, new BillActionRequest { RowVersion = bill.RowVersion }))).IsSuccess.Should().BeTrue();
        AsWaiter(s);

        var refused = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }, Guid.NewGuid()));

        refused.Error!.Code.Should().Be(ErrorCodes.InvoiceFinalized);
        refused.Error.Data.Should().BeOfType<AppendConflictDto>().Which.Reason.Should().Be(AppendConflictReasons.InvoiceFinalized);
    }

    [Fact]
    public async Task AppendAfterPayment_CreatesSupplementalOrderNotAChangeToThePaidBill()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        AsCashier(s, CounterOne);
        var paid = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, bill.GrandTotal), Guid.NewGuid()))).Value;
        paid.Status.Should().Be(BillStatus.Settled);
        AsWaiter(s);
        var parentChairs = (await SendAsync(new GetOrderQuery(order.Id))).Value.ChairNumbers;
        parentChairs.Should().HaveCount(2);

        var append = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, Guid.NewGuid()));
        var key = Guid.NewGuid();
        var supplemental = await SendAsync(new CreateSupplementalOrderCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, key));

        append.Error!.Code.Should().Be(ErrorCodes.OrderPaid);
        append.Error.Data.Should().BeOfType<AppendConflictDto>().Which.Reason.Should().Be(AppendConflictReasons.Paid);
        supplemental.IsSuccess.Should().BeTrue(supplemental.Error?.Message);
        var child = supplemental.Value;
        child.Id.Should().NotBe(order.Id);
        child.ParentOrderId.Should().Be(order.Id);
        child.ParentOrderNumber.Should().Be(order.OrderNumber);
        child.Status.Should().Be(OrderStatus.Submitted);
        child.TableId.Should().Be(s.Tables[0]);
        child.ChairNumbers.Should().Equal(parentChairs, "the party is still sitting where it sat");
        child.Tickets.Should().ContainSingle().Which.TicketNumber.Should().Be($"{child.OrderNumber}-1");
        child.Items.Should().ContainSingle().Which.Quantity.Should().Be(2);

        // The paid bill and its order are exactly as they were.
        var parentBill = (await SendAsync(new GetBillQuery(bill.Id))).Value;
        parentBill.Status.Should().Be(BillStatus.Settled);
        parentBill.GrandTotal.Should().Be(bill.GrandTotal);
        parentBill.Items.Should().ContainSingle();
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Completed);
        (await TableStatusAsync(s.Tables[0])).Should().NotBe(TableStatus.Available);
        (await QueryAsync(db => db.Chairs.Where(c => c.TableId == s.Tables[0] && c.IsActive && c.Status != ChairStatus.Free).Select(c => c.Status).ToListAsync()))
            .Should().HaveCount(2).And.OnlyContain(st => st == ChairStatus.Occupied);

        // The same request again returns that order instead of a second one.
        var again = await SendAsync(new CreateSupplementalOrderCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, key));
        again.Value.Id.Should().Be(child.Id);
        (await QueryAsync(db => db.Orders.CountAsync(o => o.ParentOrderId == order.Id))).Should().Be(1);
        (await AuditCountAsync(Common.AuditActions.OrderSupplementalCreated)).Should().Be(1);

        // Its own bill, paid on its own; the party then leaves and the table is free.
        await ServeAllAsync(s, child.Id);
        var childBill = (await SendAsync(new RequestBillCommand(child.Id))).Value;
        childBill.Id.Should().NotBe(bill.Id);
        childBill.Subtotal.Should().Be(50m);
        AsCashier(s, CounterOne);
        (await SendAsync(new AddPaymentCommand(childBill.Id, Cash(childBill.RowVersion, childBill.GrandTotal), Guid.NewGuid()))).Value.Status.Should().Be(BillStatus.Settled);
        (await SendAsAdminAsync(new MarkGroupDepartedCommand(child.Id))).IsSuccess.Should().BeTrue();
        (await TableStatusAsync(s.Tables[0])).Should().Be(TableStatus.Available);
    }

    [Fact]
    public async Task SupplementalOrder_IsRefusedWhileTheOrderTakesItemsNormally_AndOnceThePartyHasLeft()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));
        var early = await SendAsync(new CreateSupplementalOrderCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }, Guid.NewGuid()));
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        AsCashier(s, CounterOne);
        (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, bill.GrandTotal), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        (await SendAsAdminAsync(new MarkGroupDepartedCommand(order.Id))).IsSuccess.Should().BeTrue();
        AsWaiter(s);

        var late = await SendAsync(new CreateSupplementalOrderCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }, Guid.NewGuid()));

        early.Error!.Code.Should().Be(ErrorCodes.BusinessRule);
        early.Error.Message.Should().Contain("add items");
        late.Error!.Code.Should().Be(ErrorCodes.BusinessRule);
        late.Error.Message.Should().Contain("left");
        (await QueryAsync(db => db.Orders.CountAsync(o => o.ParentOrderId != null))).Should().Be(0);
    }

    [Fact]
    public async Task SupplementalOrder_OfAPartPaidBill_SharesTheTable_AndLeavesTheParentsBillAlone()
    {
        var s = await SetupAsync();
        var order = await ServedOrderAsync(s, s.Tables[0], Line(s.Biryani, 1));
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        AsCashier(s, CounterOne);
        var part = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill.RowVersion, 100m), Guid.NewGuid()))).Value;
        part.PaymentStatus.Should().Be(PaymentStatus.PartiallyPaid);
        AsWaiter(s);

        var append = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }, Guid.NewGuid()));
        var supplemental = await SendAsync(new CreateSupplementalOrderCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }, Guid.NewGuid()));

        append.Error!.Code.Should().Be(ErrorCodes.OrderPaid);
        supplemental.IsSuccess.Should().BeTrue(supplemental.Error?.Message);
        supplemental.Value.ParentOrderId.Should().Be(order.Id);
        (await SendAsync(new GetBillQuery(bill.Id))).Value.PaidAmount.Should().Be(100m);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Billed);
    }

    // AO4: a waiter adds items while the counter takes the bill at the same moment. Whichever commits first, the bill never misses an
    // item that stayed on the order: either the batch is on the bill, or the append was refused with "withdraw the bill request first".
    [Fact]
    public async Task AppendAndRequestBillAtOnce_TheBillAlwaysMatchesTheOrder()
    {
        var s = await SetupAsync(tableCount: 4);
        for (var round = 0; round < 4; round++)
        {
            var order = await ServedOrderAsync(s, s.Tables[round], Line(s.Biryani, 1));
            AsWaiter(s);

            var appendTask = Task.Run(() => SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, Guid.NewGuid())));
            var billTask = Task.Run(() => SendAsync(new RequestBillCommand(order.Id)));
            await Task.WhenAll(appendTask, billTask);

            var (append, bill) = (await appendTask, await billTask);
            if (bill.IsFailure)
            {
                // The bill request lost the race to the append: the client sends it again and the bill then covers the new batch.
                bill.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
                bill = await SendAsync(new RequestBillCommand(order.Id));
            }

            bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
            if (append.IsFailure)
            {
                append.Error!.Code.Should().Be(ErrorCodes.WithdrawBillFirst, "the bill came first, so the append names the way out");
            }

            var onOrder = (await SendAsync(new GetOrderQuery(order.Id))).Value.Items.Where(i => i.Status != OrderItemStatus.Cancelled).Sum(i => i.Quantity);
            bill.Value.Items.Sum(i => i.Quantity).Should().Be(onOrder, $"round {round}: nothing ordered is missing from the bill");
        }
    }

    // AO1 (Phase 6 Task 6): one visit, three batches. KOT #001 (Biryani x4, Naan x2), KOT #002 (Naan x2 only), KOT #003 (Biryani x2): the same order,
    // only the new items reach the kitchen each time, earlier lines are unchanged, stock is taken for the new quantity only, and one bill covers it all.
    [Fact]
    public async Task ThreeAppends_ProduceKot001_002_003_AndOneOutstandingBill()
    {
        var s = await SetupAsync();
        (await SendAsAdminAsync(new SetMenuItemStockCommand(s.Naan, new SetStockRequest { Mode = StockTrackingMode.Exact, Quantity = 100 }))).IsSuccess.Should().BeTrue();
        async Task<int> NaanLeftAsync() => await QueryAsync(db => db.MenuItems.Where(m => m.Id == s.Naan).Select(m => m.StockRemaining ?? 0).SingleAsync());

        var order = await SendAsync(s, s.Tables[0], Line(s.Biryani, 4), Line(s.Naan, 2));
        (await NaanLeftAsync()).Should().Be(98);

        AsWaiter(s);
        var second = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, Guid.NewGuid()));
        second.IsSuccess.Should().BeTrue(second.Error?.Message);
        (await NaanLeftAsync()).Should().Be(96, "only the new quantity is taken");
        var third = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Biryani, 2) } }, Guid.NewGuid()));
        third.IsSuccess.Should().BeTrue(third.Error?.Message);
        (await NaanLeftAsync()).Should().Be(96, "a batch without naan takes no naan");

        var detail = (await SendAsync(new GetOrderQuery(order.Id))).Value;
        detail.Id.Should().Be(order.Id);
        detail.Tickets.Select(t => t.BatchNumber).Should().Equal(1, 2, 3);
        detail.Tickets.Select(t => t.TicketNumber).Should().OnlyHaveUniqueItems();
        detail.Items.Where(i => i.BatchNumber == 1).Select(i => (i.MenuItemId, i.Quantity)).Should().BeEquivalentTo(new[] { (s.Biryani, 4), (s.Naan, 2) }, "the first batch is unchanged");
        detail.Items.Where(i => i.BatchNumber == 2).Select(i => (i.MenuItemId, i.Quantity)).Should().Equal((s.Naan, 2));
        detail.Items.Where(i => i.BatchNumber == 3).Select(i => (i.MenuItemId, i.Quantity)).Should().Equal((s.Biryani, 2));

        var bill = await SendAsync(new RequestBillCommand(order.Id));
        bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
        bill.Value.Subtotal.Should().Be(6 * 250m + 4 * 25m, "one bill for every batch of the visit");
        (await SendAsync(new GetOrderQuery(order.Id))).Value.Bill!.Id.Should().Be(bill.Value.Id);
    }

    private sealed record Setup(IReadOnlyList<int> Tables, int Biryani, int Naan, int Waiter, int WaiterTwo, int Cashier, int CashierTwo, int Manager, int Cook, int Admin);

    private async Task<Setup> SetupAsync(int tableCount = 1, bool allowBillBeforeReady = true)
    {
        var admin = await AdminIdAsync();
        CurrentUser.SignIn(admin, "admin", Roles.Admin);
        var section = await SendAsync(new CreateSectionCommand(new CreateSectionRequest { Name = "Hall", SortOrder = 1 }));
        var tables = new List<int>();
        for (var i = 1; i <= tableCount; i++)
        {
            var table = await SendAsync(new CreateTableCommand(new CreateTableRequest { Code = $"T{i:00}", SectionId = section.Value.Id, Capacity = 4 }));
            tables.Add(table.Value.Id);
        }

        var category = await SendAsync(new CreateCategoryCommand(new CreateCategoryRequest { Name = "Mains", SortOrder = 1 }));
        var gst = await SendAsync(new CreateTaxCommand(new SaveTaxRequest { Name = "GST 5%", Code = "GST5", RatePercent = 5m }));
        var main = await QueryAsync(db => db.PreparationStations.Where(p => p.Code == "MAIN").Select(p => p.Id).FirstAsync());

        async Task<int> ItemAsync(string name, decimal price)
        {
            var r = await SendAsync(new CreateMenuItemCommand(new CreateMenuItemRequest
            {
                CategoryId = category.Value.Id, Name = name, Price = price, TaxId = gst.Value.Id, PreparationStationId = main,
            }));
            r.IsSuccess.Should().BeTrue(r.Error?.Message);
            return r.Value.Id;
        }

        var setup = new Setup(
            tables,
            await ItemAsync("Chicken Biryani", 250m),
            await ItemAsync("Butter Naan", 25m),
            (await CreateUserAsync("waiter1", "secret1", Roles.Waiter)).Id,
            (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id,
            (await CreateUserAsync("cashier1", "secret1", Roles.Cashier)).Id,
            (await CreateUserAsync("cashier2", "secret1", Roles.Cashier)).Id,
            (await CreateUserAsync("managerx", "secret1", Roles.Manager)).Id,
            (await CreateUserAsync("cook", "secret1", Roles.Kitchen)).Id,
            admin);
        await SetSettingAsync(SettingKeys.AllowBillBeforeReady, allowBillBeforeReady ? "true" : "false");

        // Cash needs an open shift on the counter that takes it (phase 13).
        await OpenShiftAsync(CounterOne, setup.Cashier, "cashier1", Roles.Cashier);
        await OpenShiftAsync(CounterTwo, setup.CashierTwo, "cashier2", Roles.Cashier);
        AsWaiter(setup);
        Realtime.Reset();
        return setup;
    }

    private void AsWaiter(Setup s)
    {
        CurrentUser.SignIn(s.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
    }

    private void AsCashier(Setup s, Guid device, int? userId = null)
    {
        var id = userId ?? s.Cashier;
        CurrentUser.SignIn(id, id == s.Cashier ? "cashier1" : "cashier2", Roles.Cashier);
        CurrentUser.DeviceId = device;
    }

    private static OrderItemInput Line(int menuItemId, int quantity) => new() { MenuItemId = menuItemId, Quantity = quantity };

    private static AddPaymentRequest Cash(string rowVersion, decimal amount, decimal? tendered = null) =>
        new() { PaymentMethodId = 1, Amount = amount, Tendered = tendered, RowVersion = rowVersion };

    private static AddPaymentRequest Upi(string rowVersion, decimal amount) =>
        new() { PaymentMethodId = 3, Amount = amount, Reference = "UPI-9876544455", RowVersion = rowVersion };

    private static ApplyDiscountRequest Manual(string rowVersion, decimal percent, string? approver = null, string? password = null) => new()
    {
        Type = DiscountType.Percentage,
        Value = percent,
        Reason = "Regular guest",
        RowVersion = rowVersion,
        Approval = approver is null ? null : new ManagerApprovalDto { ApproverUsername = approver, ApproverPassword = password! },
    };

    private static RefundRequest Refund(string rowVersion, int paymentId, decimal amount, ManagerApprovalDto? approval) =>
        new() { PaymentId = paymentId, Amount = amount, Reason = "Cold food", Approval = approval, RowVersion = rowVersion };

    private async Task<OrderDetailDto> SendAsync(Setup s, int tableId, params OrderItemInput[] items)
    {
        AsWaiter(s);
        var result = await SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = tableId, GuestCount = 2, Items = items, Submit = true }));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    private async Task<OrderDetailDto> ServedOrderAsync(Setup s, int tableId, params OrderItemInput[] items)
    {
        var order = await SendAsync(s, tableId, items);
        await ServeAllAsync(s, order.Id);
        return order;
    }

    private async Task ServeAllAsync(Setup s, int orderId)
    {
        var order = (await SendAsync(new GetOrderQuery(orderId))).Value;
        CurrentUser.SignIn(s.Cook, "cook", Roles.Kitchen);
        foreach (var ticket in order.Tickets.Where(t => t.Status == KitchenOrderStatus.New))
        {
            await SendAsync(new StartKitchenTicketCommand(ticket.Id));
            await SendAsync(new MarkKitchenTicketReadyCommand(ticket.Id));
        }

        AsWaiter(s);
        (await SendAsync(new ServeOrderCommand(orderId))).Value.Status.Should().Be(OrderStatus.Served);
    }

    private async Task<BillDetailDto> BillAsync(Setup s, int tableId, params OrderItemInput[] items)
    {
        var order = await SendAsync(s, tableId, items.Length > 0 ? items : new[] { Line(s.Biryani, 2), Line(s.Naan, 4) });
        var bill = await SendAsync(new RequestBillCommand(order.Id));
        bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
        return bill.Value;
    }

    private Task SetSettingAsync(string key, string value) =>
        QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Settings\" SET \"Value\" = {value} WHERE \"Key\" = {key}"));

    private Task<int> AuditCountAsync(string action) => QueryAsync(db => db.AuditLogs.CountAsync(a => a.Action == action));

    private Task<OrderStatus> OrderStatusAsync(int orderId) =>
        QueryAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync());

    private Task<TableStatus> TableStatusAsync(int tableId) =>
        QueryAsync(db => db.Tables.Where(t => t.Id == tableId).Select(t => t.Status).SingleAsync());



}
