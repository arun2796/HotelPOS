using System.IO;
using System.Text.Json;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

/// <summary>Phase 6 Task 1 (DRF-001/004/007, RT-010): a draft belongs to one customer, one signed-in user and one target.</summary>
public sealed class LocalDraftIdentityTests : IDisposable
{
    private const int Waiter = 7;
    private const int OtherWaiter = 8;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hotelpos-draftid-" + Guid.NewGuid().ToString("N"));
    private readonly LocalDraftStore _store;

    public LocalDraftIdentityTests()
    {
        _store = new LocalDraftStore(new AppPaths("test", _root, _root), NullLogger<LocalDraftStore>.Instance);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static LocalDraft Draft(DraftKey key, string dish, Guid? pendingKey = null) => new()
    {
        Key = key,
        TableId = key.TableId ?? 0,
        OrderId = key.OrderId,
        GuestCount = 2,
        PendingKey = pendingKey,
        Lines = new[] { new DraftLine { MenuItemId = 1, Name = dish, UnitPrice = 40m, Quantity = 1 } },
    };

    [Fact]
    public void TwoTakeawayBuilders_KeepSeparateDrafts()
    {
        var (first, second) = (DraftKey.Takeaway(Waiter, Guid.NewGuid()), DraftKey.Takeaway(Waiter, Guid.NewGuid()));

        _store.Save(Draft(first, "Idli"));
        _store.Save(Draft(second, "Dosa"));

        _store.Load(first)!.Lines.Single().Name.Should().Be("Idli");
        _store.Load(second)!.Lines.Single().Name.Should().Be("Dosa");
        _store.List(Waiter).Should().HaveCount(2);
    }

    [Fact]
    public void TwoBillLettersSameTable_KeepSeparateDrafts()
    {
        var (billA, billB) = (DraftKey.DineInNew(Waiter, 5, "A"), DraftKey.DineInNew(Waiter, 5, "B"));

        _store.Save(Draft(billA, "Idli"));
        _store.Save(Draft(billB, "Dosa"));

        _store.Load(billA)!.Lines.Single().Name.Should().Be("Idli");
        _store.Load(billB)!.Lines.Single().Name.Should().Be("Dosa");
        _store.HasDraftForTable(Waiter, 5).Should().BeTrue();
        _store.HasDraftForTable(Waiter, 6).Should().BeFalse();
    }

    [Fact]
    public void AppendDraftsForTwoOrders_DoNotOverwriteEachOther()
    {
        var (order11, order12) = (DraftKey.DineInAppend(Waiter, 5, 11), DraftKey.DineInAppend(Waiter, 5, 12));

        _store.Save(Draft(order11, "Idli"));
        _store.Save(Draft(order12, "Dosa"));
        _store.Delete(order11);

        _store.Load(order11).Should().BeNull();
        _store.Load(order12)!.Lines.Single().Name.Should().Be("Dosa");
    }

    [Fact]
    public void OtherUsersDrafts_AreNotListed()
    {
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 5), "Idli"));
        _store.Save(Draft(DraftKey.Takeaway(OtherWaiter, Guid.NewGuid()), "Dosa"));

        _store.List(Waiter).Should().ContainSingle().Which.Key.UserId.Should().Be(Waiter);
        _store.HasDraftForTable(OtherWaiter, 5).Should().BeFalse();
        _store.Load(DraftKey.DineInNew(OtherWaiter, 5)).Should().BeNull();
    }

    [Fact]
    public void UserIdsThatShareADigitPrefix_NeverSeeEachOthersDrafts()
    {
        _store.Save(Draft(DraftKey.DineInNew(12, 5), "Idli"));

        _store.List(1).Should().BeEmpty();
        _store.List(12).Should().HaveCount(1);
    }

    private void WriteLegacy(int slot, object draft)
    {
        Directory.CreateDirectory(Path.Combine(_root, "test", "drafts"));
        File.WriteAllText(Path.Combine(_root, "test", "drafts", $"table-{slot}.json"), JsonSerializer.Serialize(draft, PosJson.Options));
    }

    [Fact]
    public void LegacyDraft_IsMigratedAsNeedsReview()
    {
        // The shape the old store wrote: no key, one file per table id (-1 takeaway, -2 delivery).
        WriteLegacy(5, new { tableId = 5, tableCode = "T05", mode = OrderBuilderMode.NewOrder, guestCount = 3, lines = new[] { new { menuItemId = 1, name = "Idli", unitPrice = 40m, quantity = 2 } } });
        WriteLegacy(-1, new { tableId = -1, mode = OrderBuilderMode.NewOrder, guestCount = 1, lines = new[] { new { menuItemId = 1, name = "Dosa", unitPrice = 40m, quantity = 1 } } });

        var drafts = _store.List(Waiter);

        drafts.Should().HaveCount(2).And.OnlyContain(d => d.NeedsReview && d.Key.UserId == Waiter);
        drafts.Should().Contain(d => d.Key.Kind == DraftKind.DineInNew && d.Key.TableId == 5 && d.ItemCount == 2);
        drafts.Should().Contain(d => d.Key.Kind == DraftKind.Takeaway);
        Directory.GetFiles(Path.Combine(_root, "test", "drafts"), "table-*.json").Should().BeEmpty("the old files are moved, not copied");
        _store.Load(DraftKey.DineInNew(Waiter, 5))!.GuestCount.Should().Be(3);
    }

    [Fact]
    public void LegacyDraftWithAnUnconfirmedSend_KeepsItsKey()
    {
        var key = Guid.NewGuid();
        WriteLegacy(5, new { tableId = 5, mode = OrderBuilderMode.NewOrder, guestCount = 2, pendingKey = key, lines = new[] { new { menuItemId = 1, name = "Idli", unitPrice = 40m, quantity = 1 } } });

        var migrated = _store.Load(DraftKey.DineInNew(Waiter, 5));

        migrated!.PendingKey.Should().Be(key);
        _store.List(Waiter).Single().State.Should().Be(DraftState.WaitingForConfirmation);
    }

    [Fact]
    public void ACorruptDraftFile_IsIgnored_NotThrown()
    {
        Directory.CreateDirectory(Path.Combine(_root, "test", "drafts"));
        File.WriteAllText(Path.Combine(_root, "test", "drafts", "table-5.json"), "{ not json");
        File.WriteAllText(Path.Combine(_root, "test", "drafts", DraftKey.DineInNew(Waiter, 6).StorageId + ".json"), "{ not json");

        _store.List(Waiter).Should().BeEmpty();
        _store.Load(DraftKey.DineInNew(Waiter, 6)).Should().BeNull();
    }

    [Fact]
    public void APendingSend_ShowsAsWaiting_AFailedOneShowsItsMessage_AnyOtherIsUnsent()
    {
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 1), "Idli"));
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 2), "Idli", pendingKey: Guid.NewGuid()));
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 3), "Idli") with { LastError = "Idli is sold out." });

        var states = _store.List(Waiter).ToDictionary(d => d.Key.TableId!.Value);

        states[1].State.Should().Be(DraftState.Unsent);
        states[2].State.Should().Be(DraftState.WaitingForConfirmation);
        states[3].State.Should().Be(DraftState.Failed);
        states[3].Message.Should().Be("Idli is sold out.");
    }
}

public sealed partial class OrderBuilderViewModelTests
{
    private static IAuthSession SessionOf(int userId)
    {
        var session = Substitute.For<IAuthSession>();
        session.User.Returns(new CurrentUserDto { Id = userId, Username = "u" + userId });
        return session;
    }

    private async Task<OrderBuilderViewModel> OpenAsUserAsync(int userId, OrderBuilderContext context)
    {
        var cache = Substitute.For<IMenuCache>();
        cache.Menu.Returns(Menu);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts,
            new OrderSubmitter(NullLogger<OrderSubmitter>.Instance), _navigation, _dialogs, Substitute.For<INotificationService>(), _preferences,
            session: SessionOf(userId));
        await vm.OnNavigatedToAsync(context);
        return vm;
    }

    private static OrderBuilderContext Takeaway(Guid? draftId = null) =>
        new(null, string.Empty, OrderBuilderMode.NewOrder, 1, OrderType: OrderType.Takeaway, DraftId: draftId);

    private void AddButterNaan(OrderBuilderViewModel vm)
    {
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);
    }

    [Fact]
    public async Task TwoTakeawayBuilders_KeepSeparateDrafts_NeitherRestoresTheOthersItems()
    {
        var first = await OpenAsUserAsync(7, Takeaway());
        AddButterNaan(first);
        first.OnNavigatedFrom();

        var second = await OpenAsUserAsync(7, Takeaway());

        second.Cart.Should().BeEmpty("a new takeaway starts with an empty cart");
        AddButterNaan(second);
        AddButterNaan(second);
        var drafts = _drafts.List(7);
        drafts.Should().HaveCount(2).And.OnlyContain(d => d.Key.Kind == DraftKind.Takeaway);
        drafts.Select(d => d.ItemCount).OrderBy(n => n).Should().Equal(1, 2);
    }

    [Fact]
    public async Task ATakeawayDraft_IsFoundAgainByItsId()
    {
        var id = Guid.NewGuid();
        var first = await OpenAsUserAsync(7, Takeaway(id));
        AddButterNaan(first);
        first.OnNavigatedFrom();

        var reopened = await OpenAsUserAsync(7, Takeaway(id));

        reopened.Cart.Should().ContainSingle().Which.Name.Should().Be("Butter Naan");
    }

    [Fact]
    public async Task ADeliveryDraft_KeepsTheCustomerAndAddress()
    {
        var id = Guid.NewGuid();
        var context = new OrderBuilderContext(null, string.Empty, OrderBuilderMode.NewOrder, 1, OrderType: OrderType.Delivery, DraftId: id);
        var first = await OpenAsUserAsync(7, context);
        first.CustomerName = "Meena";
        first.CustomerPhone = "9876543210";
        first.DeliveryAddress = "12 Lake Road";
        AddButterNaan(first);
        first.OnNavigatedFrom();

        var reopened = await OpenAsUserAsync(7, context);

        (reopened.CustomerName, reopened.CustomerPhone, reopened.DeliveryAddress).Should().Be(("Meena", "9876543210", "12 Lake Road"));
        reopened.Cart.Should().ContainSingle();
    }

    [Fact]
    public async Task AppendDraftsForTwoOrdersOnOneTable_DoNotOverwriteEachOther()
    {
        foreach (var id in new[] { 7, 8 })
        {
            _orders.GetAsync(id, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = id, TableId = 5 }));
        }

        var first = await OpenAsUserAsync(3, new OrderBuilderContext(5, "T05", OrderBuilderMode.AppendItems, 4, OrderId: 7, OrderNumber: 1007));
        AddButterNaan(first);
        first.OnNavigatedFrom();
        var second = await OpenAsUserAsync(3, new OrderBuilderContext(5, "T05", OrderBuilderMode.AppendItems, 4, OrderId: 8, OrderNumber: 1008));
        second.Cart.Should().BeEmpty("order 8 has no draft of its own yet");
        AddButterNaan(second);
        AddButterNaan(second);

        _drafts.Load(DraftKey.DineInAppend(3, 5, 7))!.Lines.Single().Quantity.Should().Be(1);
        _drafts.Load(DraftKey.DineInAppend(3, 5, 8))!.Lines.Single().Quantity.Should().Be(2);
    }

    [Fact]
    public async Task ADraftOfAnotherUser_IsNotRestoredOnTheSameTable()
    {
        var waiterA = await OpenAsUserAsync(7, _context);
        AddButterNaan(waiterA);
        waiterA.OnNavigatedFrom();

        var waiterB = await OpenAsUserAsync(8, _context);

        waiterB.Cart.Should().BeEmpty("waiter 8 must not see waiter 7's cart on the same terminal");
        var again = await OpenAsUserAsync(7, _context);
        again.Cart.Should().ContainSingle("waiter 7 still has it after waiter 8 came and went");
    }

    [Fact]
    public async Task ALegacyDraft_IsRestoredAndMarkedForReview_UntilTheItemsChange()
    {
        Directory.CreateDirectory(Path.Combine(_root, "test", "drafts"));
        File.WriteAllText(Path.Combine(_root, "test", "drafts", "table-5.json"), JsonSerializer.Serialize(new
        {
            tableId = 5, tableCode = "T05", mode = OrderBuilderMode.NewOrder, guestCount = 2,
            lines = new[] { new { menuItemId = 20, name = "Butter Naan", unitPrice = 50m, quantity = 1 } },
        }, PosJson.Options));

        var vm = await OpenAsUserAsync(7, _context);

        vm.Cart.Should().ContainSingle();
        vm.DraftNeedsReview.Should().BeTrue();
        AddButterNaan(vm);
        vm.DraftNeedsReview.Should().BeFalse("the waiter changed it: it is theirs now");
    }
}
