using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

public class OrderSubmitterTests
{
    private readonly OrderSubmitter _submitter = new(new[] { TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero }, NullLogger<OrderSubmitter>.Instance);

    [Fact]
    public async Task ConnectionFailures_AreRetriedWithTheSameRequest_UntilTheServerAnswers()
    {
        var calls = 0;
        var outcome = await _submitter.SendAsync(_ => Task.FromResult(++calls < 3
            ? ApiResult<int>.ConnectionFailure("offline")
            : ApiResult<int>.Ok(1001)));

        calls.Should().Be(3);
        outcome.Status.Should().Be(SendStatus.Succeeded);
        outcome.Data.Should().Be(1001);
    }

    [Fact]
    public async Task AfterAllRetries_TheResultIsUnconfirmed_NotFailed()
    {
        var calls = 0;
        var outcome = await _submitter.SendAsync(_ =>
        {
            calls++;
            return Task.FromResult(ApiResult<int>.ConnectionFailure("offline"));
        });

        calls.Should().Be(4);
        outcome.Status.Should().Be(SendStatus.Unconfirmed);
    }

    [Fact]
    public async Task ARejection_IsNotRetried()
    {
        var calls = 0;
        var outcome = await _submitter.SendAsync(_ =>
        {
            calls++;
            return Task.FromResult(ApiResult<int>.Fail(ErrorCodes.BusinessRule, "Sold out"));
        });

        calls.Should().Be(1);
        outcome.Status.Should().Be(SendStatus.Rejected);
    }
}

public sealed partial class OrderBuilderViewModelTests : IDisposable
{
    private static readonly MenuDto Menu = new()
    {
        Version = 3,
        Categories = new[] { new MenuCategoryDto(1, "Biryani", 1), new MenuCategoryDto(2, "Breads", 2) },
        Items = new[]
        {
            new MenuEntryDto { Id = 10, CategoryId = 1, Name = "Chicken Biryani", Code = "CB1", Price = 260m, IsAvailable = true, ModifierGroupIds = new[] { 1 } },
            new MenuEntryDto { Id = 20, CategoryId = 2, Name = "Butter Naan", Price = 50m, IsAvailable = true },
            new MenuEntryDto { Id = 21, CategoryId = 2, Name = "Garlic Naan", Price = 60m, IsAvailable = false },
        },
        ModifierGroups = new[]
        {
            new MenuModifierGroupDto
            {
                Id = 1, Name = "Spice level", MinSelections = 1, MaxSelections = 1,
                Options = new[] { new MenuModifierOptionDto(101, "Mild", 0m), new MenuModifierOptionDto(102, "Spicy", 10m) },
            },
        },
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hotelpos-builder-" + Guid.NewGuid().ToString("N"));
    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();
    private readonly LocalDraftStore _drafts;
    private readonly FakeUserPreferences _preferences = new();
    private readonly OrderBuilderContext _context = new(5, "T05", OrderBuilderMode.NewOrder, 4);

    public OrderBuilderViewModelTests()
    {
        _drafts = new LocalDraftStore(new AppPaths("test", _root, _root), NullLogger<LocalDraftStore>.Instance);
        // Phase 17 (RC2): opening a draft with an unconfirmed key asks the server by key; "not found" is the neutral answer (tests that care override it).
        _orders.GetByKeyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.NotFound, "No order"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task EveryCartChange_IsSavedLocally_AndRestoredWhenTheTableIsOpenedAgain()
    {
        var first = await OpenAsync();
        first.SelectedCategory = first.Categories[1];
        first.AddItemCommand.Execute(first.Items[0]);
        first.AddItemCommand.Execute(first.Items[0]);
        first.EditNoteCommand.Execute(first.Cart[0]);
        first.AddQuickNoteCommand.Execute("Less oil");
        first.ApplyNoteCommand.Execute(null);
        first.OnNavigatedFrom();

        var reopened = await OpenAsync();

        var line = reopened.Cart.Should().ContainSingle().Subject;
        line.Name.Should().Be("Butter Naan");
        line.Quantity.Should().Be(2);
        line.Notes.Should().Be("Less oil");
        reopened.GuestCount.Should().Be(4);
    }

    [Fact]
    public async Task ItemsWithModifiers_OpenThePicker_WhichEnforcesTheGroupRules()
    {
        var vm = await OpenAsync();

        vm.AddItemCommand.Execute(vm.Items.Single(i => i.Name == "Chicken Biryani"));
        vm.ConfirmPickerCommand.Execute(null);
        vm.Picker!.ErrorMessage.Should().Contain("Spice level");

        vm.ToggleOptionCommand.Execute(vm.Picker.Groups[0].Options[1]);
        vm.PickerQuantityCommand.Execute("1");
        vm.ConfirmPickerCommand.Execute(null);

        vm.Picker.Should().BeNull();
        var line = vm.Cart.Should().ContainSingle().Subject;
        line.Quantity.Should().Be(2);
        line.ModifierOptionIds.Should().Equal(102);
        line.LineTotal.Should().Be(540m);
        vm.SummaryText.Should().Be("2 items · total ₹540.00");
    }

    [Fact]
    public async Task SoldOutItems_CannotBeAdded()
    {
        var vm = await OpenAsync();
        vm.SelectedCategory = vm.Categories[1];

        vm.AddItemCommand.Execute(vm.Items.Single(i => i.Name == "Garlic Naan"));

        vm.Cart.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_UsesOneKey_ClearsTheLocalDraft_AndGoesBackToTheTable()
    {
        Guid? usedKey = null;
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Do<Guid>(k => usedKey = k), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 1, OrderNumber = 1001, Status = OrderStatus.Submitted }));
        var vm = await OpenAsync();
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).CreateAsync(
            Arg.Is<CreateOrderRequest>(r => r.Submit && r.TableId == 5 && r.GuestCount == 4 && r.Items.Single().MenuItemId == 20),
            Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        usedKey.Should().NotBeNull();
        _drafts.HasDraftForTable(0, 5).Should().BeFalse();
        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Tables, 5);
    }

    [Fact]
    public async Task AnUnconfirmedSend_KeepsTheDraftAndItsKey_SoTheRetryCannotDuplicateTheOrder()
    {
        var keys = new List<Guid>();
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Do<Guid>(keys.Add), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.ConnectionFailure("offline"));
        _dialogs.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);
        var vm = await OpenAsync(new OrderSubmitter(Array.Empty<TimeSpan>(), NullLogger<OrderSubmitter>.Instance));
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.SendCommand.ExecuteAsync(null);
        await vm.SendCommand.ExecuteAsync(null);

        vm.ConnectionBanner.Should().Contain("NOT confirmed");
        keys.Should().HaveCount(2).And.OnlyContain(k => k == keys[0]);
        _drafts.Load(DraftKey.DineInNew(0, 5))!.PendingKey.Should().Be(keys[0]);
        await _navigation.DidNotReceiveWithAnyArgs().NavigateToAsync(default!, default);
    }

    // DRF-002: opening another builder on the same slot (the table, or every takeaway) deleted an unconfirmed send's
    // draft and its key; re-sending then created a second order.
    [Fact]
    public async Task UncertainSend_IsNotErasedByOpeningAnotherBuilderOnTheSameSlot()
    {
        var keys = new List<Guid>();
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Do<Guid>(keys.Add), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.ConnectionFailure("offline"));
        _dialogs.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);
        var first = await OpenAsync(new OrderSubmitter(Array.Empty<TimeSpan>(), NullLogger<OrderSubmitter>.Instance));
        first.SelectedCategory = first.Categories[1];
        first.AddItemCommand.Execute(first.Items[0]);
        await first.SendCommand.ExecuteAsync(null);
        var pending = _drafts.Load(DraftKey.DineInNew(0, 5))!;
        pending.PendingKey.Should().Be(keys[0]);
        first.OnNavigatedFrom();

        // A different scope on the same slot: items added to order #7 of the same table.
        foreach (var id in new[] { 7, 8 })
        {
            _orders.GetAsync(id, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = id, TableId = 5 }));
        }

        var second = await OpenAsync(context: new OrderBuilderContext(5, "T05", OrderBuilderMode.AppendItems, 4, OrderId: 7, OrderNumber: 1007));
        second.SelectedCategory = second.Categories[1];
        second.AddItemCommand.Execute(second.Items[0]);
        second.OnNavigatedFrom();
        var empty = await OpenAsync(context: new OrderBuilderContext(5, "T05", OrderBuilderMode.AppendItems, 4, OrderId: 8, OrderNumber: 1008));
        empty.OnNavigatedFrom();

        var kept = _drafts.Load(DraftKey.DineInNew(0, 5))!;
        kept.PendingKey.Should().Be(keys[0], "the unconfirmed send keeps its key");
        kept.Lines.Should().BeEquivalentTo(pending.Lines);
        kept.OrderId.Should().BeNull();
    }

    [Fact]
    public void GuardedSaveAndDelete_NeverTouchASlotHoldingAnotherScreensPendingKey()
    {
        var slot = DraftKey.Takeaway(0, Guid.Empty);
        var (mine, other) = (Guid.NewGuid(), Guid.NewGuid());
        _drafts.Save(new LocalDraft { Key = slot, TableId = -1, Mode = OrderBuilderMode.NewOrder, PendingKey = mine, GuestCount = 1 });

        _drafts.TrySave(new LocalDraft { Key = slot, TableId = -1, Mode = OrderBuilderMode.AppendItems, OrderId = 3, GuestCount = 1 }).Should().BeFalse();
        _drafts.TrySave(new LocalDraft { Key = slot, TableId = -1, PendingKey = other, GuestCount = 1 }).Should().BeFalse();
        _drafts.TryDelete(slot).Should().BeFalse();
        _drafts.TryDelete(slot, resolvedPendingKey: other).Should().BeFalse();
        _drafts.Load(slot)!.PendingKey.Should().Be(mine);

        _drafts.TrySave(new LocalDraft { Key = slot, TableId = -1, PendingKey = mine, GuestCount = 2 }).Should().BeTrue("the owner may update its own send");
        _drafts.TrySave(new LocalDraft { Key = slot, TableId = -1, GuestCount = 2 }, replacesPendingKey: mine).Should().BeTrue("its own resolved key frees the slot");
        _drafts.TryDelete(slot).Should().BeTrue();
        _drafts.Load(slot).Should().BeNull();
    }

    [Fact]
    public async Task ARejectedSend_KeepsTheItems_AndShowsWhy()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.BusinessRule, "Butter Naan is sold out."));
        var vm = await OpenAsync();
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.SendCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Be("Butter Naan is sold out.");
        vm.Cart.Should().ContainSingle();
        _drafts.Load(DraftKey.DineInNew(0, 5))!.PendingKey.Should().BeNull();
    }

    // Found in the real-app run: another terminal took C+D while this screen was open, so a send of B+C was rejected, but the
    // chips still showed D as free. After a rejection the seats must be re-read from the server.
    [Fact]
    public async Task ARejectedAppend_ReloadsTheSeatGroups_SoTheChipsShowWhatIsReallyTaken()
    {
        var table = new TableDto { Id = 5, Code = "T05", Capacity = 4, SeatCodes = new[] { "T05A", "T05B", "T05C", "T05D" } };
        var floor = Substitute.For<IFloorApi>();
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<TableMapDto>.Ok(new TableMapDto
        {
            Sections = new[] { new TableMapSectionDto { Id = 1, Name = "Ground", Tables = new[] { table } } },
        }));
        var onServer = new[] { "T05A" };
        _orders.GetAsync(7, Arg.Any<CancellationToken>()).Returns(_ => ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
        {
            Id = 7,
            SeatGroups = onServer.Select(s => new SeatGroupStatusDto { SeatCode = s }).ToList(),
        }));
        _orders.AppendItemsAsync(7, Arg.Any<AppendOrderItemsRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.ValidationError, "Seat T05C already belongs to the seat group T05C+D."));
        var cache = Substitute.For<IMenuCache>();
        cache.Menu.Returns(Menu);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts,
            new OrderSubmitter(NullLogger<OrderSubmitter>.Instance), _navigation, _dialogs, Substitute.For<INotificationService>(), _preferences, floor);
        await vm.OnNavigatedToAsync(new OrderBuilderContext(5, "T05", OrderBuilderMode.AppendItems, 4, OrderId: 7, OrderNumber: 1007));
        vm.SeatPicks.Single(p => p.Code == "T05D").IsTaken.Should().BeFalse("the screen opened before the other terminal ordered");

        onServer = new[] { "T05A", "T05C+D" };
        vm.SeatPicks.Single(p => p.Code == "T05C").IsOn = true;
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);
        await vm.SendCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Contain("already belongs");
        vm.SeatPicks.Single(p => p.Code == "T05D").OwnerGroup.Should().Be("T05C+D");
    }

    // Multi-seat toggle: tapping chairs toggles them into the selection; tapping a selected chair toggles it off;
    // a chair of an older multi-seat group ("T05C+D") toggles that whole group.
    [Fact]
    public async Task SeatChips_MultiSeatToggle_AndAChairOfAnOlderGroupSelectsItsGroup()
    {
        var table = new TableDto { Id = 5, Code = "T05", Capacity = 4, SeatCodes = new[] { "T05A", "T05B", "T05C", "T05D" } };
        var floor = Substitute.For<IFloorApi>();
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<TableMapDto>.Ok(new TableMapDto
        {
            Sections = new[] { new TableMapSectionDto { Id = 1, Name = "Ground", Tables = new[] { table } } },
        }));
        _orders.GetAsync(7, Arg.Any<CancellationToken>()).Returns(_ => ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
        {
            Id = 7,
            SeatGroups = new[] { "T05C+D" }.Select(s => new SeatGroupStatusDto { SeatCode = s }).ToList(),
        }));
        var cache = Substitute.For<IMenuCache>();
        cache.Menu.Returns(Menu);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts,
            new OrderSubmitter(NullLogger<OrderSubmitter>.Instance), _navigation, _dialogs, Substitute.For<INotificationService>(), _preferences, floor);
        await vm.OnNavigatedToAsync(new OrderBuilderContext(5, "T05", OrderBuilderMode.AppendItems, 4, OrderId: 7, OrderNumber: 1007));
        SeatPickViewModel Seat(string code) => vm.SeatPicks.Single(p => p.Code == code);

        // Selecting T05A turns on T05A
        Seat("T05A").IsOn = true;
        vm.SeatPicks.Where(p => p.IsOn).Select(p => p.Code).Should().Equal("T05A");
        vm.SelectedSeat.Should().Be("T05A");

        // Selecting T05B now preserves T05A and forms multi-seat group T05A+B
        Seat("T05B").IsOn = true;
        vm.SeatPicks.Where(p => p.IsOn).Select(p => p.Code).Should().Equal("T05A", "T05B");
        vm.SelectedSeat.Should().Be("T05A+B");

        // Toggling T05A off leaves T05B
        Seat("T05A").IsOn = false;
        vm.SeatPicks.Where(p => p.IsOn).Select(p => p.Code).Should().Equal("T05B");
        vm.SelectedSeat.Should().Be("T05B");

        // Toggling T05B off returns to Whole table
        Seat("T05B").IsOn = false;
        vm.SelectedSeat.Should().Be(OrderBuilderViewModel.WholeTable);
        vm.IsWholeTable.Should().BeTrue();

        // Selecting taken seat T05C selects its group (T05C + T05D)
        Seat("T05C").IsOn = true;
        vm.SeatPicks.Where(p => p.IsOn).Select(p => p.Code).Should().Equal("T05C", "T05D");
        vm.SelectedSeat.Should().Be("T05C+D");

        // Also selecting T05A combines them
        Seat("T05A").IsOn = true;
        vm.SeatPicks.Where(p => p.IsOn).Select(p => p.Code).Should().Equal("T05A", "T05C", "T05D");
        vm.SelectedSeat.Should().Be("T05A+C+D");
    }

    [Fact]
    public async Task PinAndUnpin_ArePersisted_AndFavouritesIsTheFirstCategory()
    {
        var vm = await OpenAsync();
        vm.Categories.Should().NotContain(c => c.Id == OrderBuilderViewModel.FavouritesCategoryId);
        vm.SelectedCategory = vm.Categories[1];

        vm.TogglePinCommand.Execute(vm.Items[0]);

        _preferences.PinnedItemIds.Should().Equal(20);
        vm.Categories[0].Id.Should().Be(OrderBuilderViewModel.FavouritesCategoryId);
        vm.Categories[0].Name.Should().Be("★ Favourites");
        vm.SelectedCategory!.Name.Should().Be("Breads");
        vm.Items[0].IsPinned.Should().BeTrue();

        vm.SelectedCategory = vm.Categories[0];
        vm.Items.Select(i => i.Name).Should().Equal("Butter Naan");

        vm.TogglePinCommand.Execute(vm.Items[0]);

        _preferences.PinnedItemIds.Should().BeEmpty();
        vm.Categories.Should().NotContain(c => c.Id == OrderBuilderViewModel.FavouritesCategoryId);
    }

    [Fact]
    public async Task Favourites_ListPinnedFirst_ThenTheMostOrderedOnThisTerminal()
    {
        _preferences.PinnedItemIds = new[] { 21 };
        _preferences.ItemOrderCounts = new Dictionary<int, int> { [20] = 3, [10] = 5, [999] = 50 };
        var vm = await OpenAsync();

        vm.SelectedCategory = vm.Categories[0];

        vm.Items.Select(i => i.Item.Id).Should().Equal(21, 10, 20);
    }

    [Fact]
    public async Task ASuccessfulSend_CountsEachItemOnce_AndTheCounterStoreIsCapped()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 1, OrderNumber = 1001, Status = OrderStatus.Submitted }));
        _preferences.ItemOrderCounts = Enumerable.Range(1000, OrderBuilderViewModel.MaxTrackedItems)
            .ToDictionary(id => id, _ => 1);
        var vm = await OpenAsync();
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.SendCommand.ExecuteAsync(null);

        _preferences.ItemOrderCounts[20].Should().Be(1);
        _preferences.ItemOrderCounts.Should().HaveCount(OrderBuilderViewModel.MaxTrackedItems);
    }

    [Fact]
    public async Task ARejectedSend_DoesNotCountTheItems()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.BusinessRule, "No."));
        var vm = await OpenAsync();
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.SendCommand.ExecuteAsync(null);

        _preferences.ItemOrderCounts.Should().BeEmpty();
    }

    [Theory]
    [InlineData("naan", new[] { 20, 21 })]
    [InlineData("  BUTTER ", new[] { 20 })]
    [InlineData("cb1", new[] { 10 })]
    [InlineData("zzz", new int[0])]
    public async Task SearchAsYouType_FiltersByNameOrCode_AcrossAllCategories(string text, int[] expected)
    {
        var vm = await OpenAsync();

        vm.SearchText = text;

        vm.Items.Select(i => i.Item.Id).Should().Equal(expected);

        vm.SearchText = string.Empty;

        vm.Items.Select(i => i.Item.Id).Should().Equal(10);
    }

    private async Task<OrderBuilderViewModel> OpenAsync(IOrderSubmitter? submitter = null, MenuDto? menu = null, OrderBuilderContext? context = null)
    {
        var cache = Substitute.For<IMenuCache>();
        cache.Menu.Returns(menu ?? Menu);
        _lastMenuCache = cache;
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>
        {
            new() { Key = SettingKeys.CurrencySymbol, Value = "₹" },
        }));
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts,
            submitter ?? new OrderSubmitter(NullLogger<OrderSubmitter>.Instance), _navigation, _dialogs, Substitute.For<INotificationService>(), _preferences);
        await vm.OnNavigatedToAsync(context ?? _context);
        return vm;
    }
}
