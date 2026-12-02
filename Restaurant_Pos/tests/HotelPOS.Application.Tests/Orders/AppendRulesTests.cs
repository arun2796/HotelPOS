using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Behaviors;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Menu.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Application.Tests.Orders;

// Phase 6: what an append that cannot be applied says (ORD-010), the retry of a lost race, and the append rules by order state (AO3, AO4).
public class AppendRulesTests : DatabaseTestBase
{
    public AppendRulesTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    // ORD-010: the 409 of an append names the order's current version, so the client keeps its cart and can review and resend.
    [Fact]
    public async Task AppendOnAnOrderLockedByAnotherWaiter_AnswersWithTheAppendConflictDto()
    {
        var s = await SetupAsync();
        await SetSettingAsync(SettingKeys.AllowAnyWaiterToEditOrders, "true");
        await AsAsync(s.WaiterA, "waitera");
        var order = await CreateAsync(s, Line(s.Naan, 1));
        (await SendAsync(new AcquireOrderLockCommand(order.Id))).IsSuccess.Should().BeTrue();

        await AsAsync(s.WaiterB, "waiterb");
        var refused = await SendAsync(new AppendOrderItemsCommand(order.Id, Request(Line(s.Naan, 2)), Guid.NewGuid()));

        refused.Error!.Code.Should().Be(ErrorCodes.OrderLocked);
        var conflict = refused.Error.Data.Should().BeOfType<AppendConflictDto>().Subject;
        conflict.Reason.Should().Be(AppendConflictReasons.Locked);
        conflict.CurrentItemsCount.Should().Be(1);
        conflict.OrderRowVersion.Should().Be((await SendAsync(new GetOrderQuery(order.Id))).Value.RowVersion);
    }

    // ORD-010: a keyed append that lost a race is run once more in a new transaction.
    [Fact]
    public async Task ConflictRetry_RunsAKeyedCommandAgain_AndAnswersWithTheSecondResult()
    {
        var s = await SetupAsync();
        await AsAsync(s.WaiterA, "waitera");
        var order = await CreateAsync(s, Line(s.Naan, 1));
        var behavior = Behavior();
        var attempts = 0;

        var result = await behavior.Handle(new ProbeAppend(order.Id, true), _ =>
        {
            attempts++;
            return Task.FromResult(attempts == 1
                ? Result<OrderDetailDto>.Failure(AppErrors.Concurrency("order"))
                : Result<OrderDetailDto>.Ok(order));
        }, CancellationToken.None);

        attempts.Should().Be(2);
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ConflictRetry_AfterTheLastAttempt_DescribesTheOrderAsItIsNow()
    {
        var s = await SetupAsync();
        await AsAsync(s.WaiterA, "waitera");
        var order = await CreateAsync(s, Line(s.Naan, 1));
        var attempts = 0;

        var result = await Behavior().Handle(new ProbeAppend(order.Id, true), _ =>
        {
            attempts++;
            return Task.FromResult(Result<OrderDetailDto>.Failure(AppErrors.Concurrency("order")));
        }, CancellationToken.None);

        attempts.Should().Be(2, "one retry, not a loop");
        result.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        var conflict = result.Error.Data.Should().BeOfType<AppendConflictDto>().Subject;
        conflict.Reason.Should().Be(AppendConflictReasons.Changed);
        conflict.CurrentItemsCount.Should().Be(1);
        conflict.OrderRowVersion.Should().Be(order.RowVersion);
    }

    [Fact]
    public async Task ConflictRetry_DoesNotRunAnUnkeyedCommandAgain_AndLeavesOtherFailuresAlone()
    {
        var s = await SetupAsync();
        await AsAsync(s.WaiterA, "waitera");
        var order = await CreateAsync(s, Line(s.Naan, 1));
        var attempts = 0;

        var unkeyed = await Behavior().Handle(new ProbeAppend(order.Id, false), _ =>
        {
            attempts++;
            return Task.FromResult(Result<OrderDetailDto>.Failure(AppErrors.Concurrency("order")));
        }, CancellationToken.None);
        var other = await Behavior().Handle(new ProbeAppend(order.Id, true), _ =>
        {
            attempts++;
            return Task.FromResult(Result<OrderDetailDto>.Failure(AppErrors.Forbidden()));
        }, CancellationToken.None);

        attempts.Should().Be(2, "one attempt each");
        unkeyed.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        other.Error!.Code.Should().Be(ErrorCodes.Forbidden);
    }

    // ORD-010 end to end: two terminals add to the same order at the same moment; both batches land, once each.
    [Fact]
    public async Task TwoKeyedAppendsAtOnce_BothBatchesLand_WithOneTicketEach()
    {
        var s = await SetupAsync();
        await AsAsync(s.WaiterA, "waitera");
        var order = await CreateAsync(s, Line(s.Naan, 1));
        var expectedBatches = 1;

        // Several rounds: a collision is a matter of timing, so give it every chance to happen.
        for (var round = 0; round < 4; round++)
        {
            var results = await Task.WhenAll(
                Task.Run(() => SendAsync(new AppendOrderItemsCommand(order.Id, Request(Line(s.Naan, 1)), Guid.NewGuid()))),
                Task.Run(() => SendAsync(new AppendOrderItemsCommand(order.Id, Request(Line(s.Naan, 2)), Guid.NewGuid()))));
            results.Should().OnlyContain(r => r.IsSuccess, string.Join("; ", results.Where(r => r.IsFailure).Select(r => r.Error!.Message)));
            expectedBatches += 2;
        }

        var tickets = await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == order.Id).Select(k => k.TicketNumber).ToListAsync());
        tickets.Should().HaveCount(expectedBatches).And.OnlyHaveUniqueItems();
        (await SendAsync(new GetOrderQuery(order.Id))).Value.Items.Select(i => i.BatchNumber).Distinct().Should().HaveCount(expectedBatches);
    }

    private ConflictRetryBehavior<ProbeAppend, Result<OrderDetailDto>> Behavior() => new(Get<IAppDbContext>());

    private sealed record ProbeAppend(int OrderId, bool RetryOnConflict) : IRequest<Result<OrderDetailDto>>, IRetryOnConflict;

    private sealed record Setup(int TableId, int Naan, int Biryani, int WaiterA, int WaiterB, int Manager);

    private async Task<Setup> SetupAsync()
    {
        CurrentUser.SignIn(await AdminIdAsync(), "admin", Roles.Admin);
        var section = await SendAsync(new CreateSectionCommand(new CreateSectionRequest { Name = "Ground Floor", SortOrder = 1 }));
        var table = await SendAsync(new CreateTableCommand(new CreateTableRequest { Code = "T05", SectionId = section.Value.Id, Capacity = 4 }));
        var category = await SendAsync(new CreateCategoryCommand(new CreateCategoryRequest { Name = "Mains", SortOrder = 1 }));
        var tax = await SendAsync(new CreateTaxCommand(new SaveTaxRequest { Name = "GST 5%", Code = "GST5", RatePercent = 5m }));
        var station = await QueryAsync(db => db.PreparationStations.Select(p => p.Id).FirstAsync());

        async Task<int> ItemAsync(string name, decimal price)
        {
            var created = await SendAsync(new CreateMenuItemCommand(new CreateMenuItemRequest
            {
                CategoryId = category.Value.Id, Name = name, Price = price, TaxId = tax.Value.Id, PreparationStationId = station,
            }));
            created.IsSuccess.Should().BeTrue(created.Error?.Message);
            return created.Value.Id;
        }

        var naan = await ItemAsync("Butter Naan", 50m);
        var biryani = await ItemAsync("Chicken Biryani", 260m);
        var waiterA = await CreateUserAsync("waitera", "secret1", Roles.Waiter);
        var waiterB = await CreateUserAsync("waiterb", "secret1", Roles.Waiter);
        var manager = await CreateUserAsync("managerx", "secret1", Roles.Manager);
        Realtime.Reset();
        return new Setup(table.Value.Id, naan, biryani, waiterA.Id, waiterB.Id, manager.Id);
    }

    private Task AsAsync(int userId, string name, string role = Roles.Waiter)
    {
        CurrentUser.SignIn(userId, name, role);
        return Task.CompletedTask;
    }

    private static OrderItemInput Line(int menuItemId, int quantity) => new() { MenuItemId = menuItemId, Quantity = quantity };

    private static AppendOrderItemsRequest Request(params OrderItemInput[] items) => new() { Items = items };

    private async Task<OrderDetailDto> CreateAsync(Setup s, params OrderItemInput[] items)
    {
        var result = await SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = s.TableId, GuestCount = 2, Items = items, Submit = true }));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    private Task SetSettingAsync(string key, string value) =>
        QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Settings\" SET \"Value\" = {value} WHERE \"Key\" = {key}"));
}
