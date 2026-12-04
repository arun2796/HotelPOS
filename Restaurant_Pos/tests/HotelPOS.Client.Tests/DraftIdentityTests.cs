using System.Text.Json;
using FluentAssertions;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>Phase 6 Task 1 (DRF-001/004/007, RT-010): a draft belongs to one customer, one signed-in user and one target.</summary>
public class DraftIdentityTests
{
    private const int Waiter = 7;
    private const int OtherWaiter = 8;

    private readonly FakeBrowserStorage _storage = new();

    private DraftStore Store() => new(_storage);

    private static WebDraft Draft(DraftKey key, string dish, Guid? pendingKey = null) => new()
    {
        Key = key,
        TableId = key.TableId ?? 0,
        OrderId = key.OrderId,
        PendingKey = pendingKey,
        Lines = new[] { new WebDraftLine { MenuItemId = 1, Name = dish, UnitPrice = 40m, Quantity = 1 } },
    };

    [Fact]
    public async Task TwoTakeawayBuilders_KeepSeparateDrafts()
    {
        var store = Store();
        var (first, second) = (DraftKey.Takeaway(Waiter, Guid.NewGuid()), DraftKey.Takeaway(Waiter, Guid.NewGuid()));

        await store.SaveAsync(Draft(first, "Idli"));
        await store.SaveAsync(Draft(second, "Dosa"));

        (await store.LoadAsync(first))!.Lines.Single().Name.Should().Be("Idli");
        (await store.LoadAsync(second))!.Lines.Single().Name.Should().Be("Dosa");
        (await store.ListAsync(Waiter)).Should().HaveCount(2);
    }

    [Fact]
    public async Task TwoBillLettersSameTable_KeepSeparateDrafts()
    {
        var store = Store();
        var (billA, billB) = (DraftKey.DineInNew(Waiter, 5, "A"), DraftKey.DineInNew(Waiter, 5, "B"));

        await store.SaveAsync(Draft(billA, "Idli"));
        await store.SaveAsync(Draft(billB, "Dosa"));

        (await store.LoadAsync(billA))!.Lines.Single().Name.Should().Be("Idli");
        (await store.LoadAsync(billB))!.Lines.Single().Name.Should().Be("Dosa");
        (await store.TablesWithDraftsAsync(Waiter)).Should().Equal(5);
    }

    [Fact]
    public async Task AppendDraftsForTwoOrders_DoNotOverwriteEachOther()
    {
        var store = Store();
        var (order11, order12) = (DraftKey.DineInAppend(Waiter, 5, 11), DraftKey.DineInAppend(Waiter, 5, 12));

        await store.SaveAsync(Draft(order11, "Idli"));
        await store.SaveAsync(Draft(order12, "Dosa"));
        await store.RemoveAsync(order11);

        (await store.LoadAsync(order11)).Should().BeNull();
        (await store.LoadAsync(order12))!.Lines.Single().Name.Should().Be("Dosa");
    }

    [Fact]
    public async Task AnAppendDraft_AndANewOrderDraftOnTheSameTable_AreDifferentDrafts()
    {
        var store = Store();

        await store.SaveAsync(Draft(DraftKey.DineInNew(Waiter, 5), "Idli"));
        await store.SaveAsync(Draft(DraftKey.DineInAppend(Waiter, 5, 11), "Dosa"));

        (await store.ListAsync(Waiter)).Should().HaveCount(2);
    }

    [Fact]
    public async Task OtherUsersDrafts_AreNotListed()
    {
        var store = Store();
        await store.SaveAsync(Draft(DraftKey.DineInNew(Waiter, 5), "Idli"));
        await store.SaveAsync(Draft(DraftKey.Takeaway(OtherWaiter, Guid.NewGuid()), "Dosa"));

        var mine = await store.ListAsync(Waiter);

        mine.Should().ContainSingle().Which.Key.UserId.Should().Be(Waiter);
        (await store.TablesWithDraftsAsync(OtherWaiter)).Should().BeEmpty();
        (await store.LoadAsync(DraftKey.DineInNew(OtherWaiter, 5))).Should().BeNull("the same table under another user is another slot");
    }

    [Fact]
    public async Task UserIdsThatShareADigitPrefix_NeverSeeEachOthersDrafts()
    {
        var store = Store();
        await store.SaveAsync(Draft(DraftKey.DineInNew(12, 5), "Idli"));

        (await store.ListAsync(1)).Should().BeEmpty();
        (await store.ListAsync(12)).Should().HaveCount(1);
    }

    [Fact]
    public async Task LegacyDraft_IsMigratedAsNeedsReview()
    {
        _storage.Items["hotelpos.draft.5"] = JsonSerializer.Serialize(new WebDraft
        {
            TableId = 5, Guests = 3, Lines = new[] { new WebDraftLine { MenuItemId = 1, Name = "Idli", UnitPrice = 40m, Quantity = 2 } },
        }, PosJson.Options);
        _storage.Items["hotelpos.draft.-2"] = JsonSerializer.Serialize(new WebDraft
        {
            TableId = -2, Lines = new[] { new WebDraftLine { MenuItemId = 1, Name = "Dosa", UnitPrice = 40m, Quantity = 1 } },
        }, PosJson.Options);

        var drafts = await Store().ListAsync(Waiter);

        drafts.Should().HaveCount(2).And.OnlyContain(d => d.NeedsReview && d.Key.UserId == Waiter);
        drafts.Should().Contain(d => d.Key.Kind == DraftKind.DineInNew && d.Key.TableId == 5 && d.ItemCount == 2);
        drafts.Should().Contain(d => d.Key.Kind == DraftKind.Delivery);
        _storage.Items.Keys.Should().NotContain(k => k.StartsWith("hotelpos.draft.", StringComparison.Ordinal), "the old slots are moved, not copied");
        (await Store().LoadAsync(DraftKey.DineInNew(Waiter, 5)))!.Guests.Should().Be(3);
    }

    [Fact]
    public async Task LegacyDraftWithAnUnconfirmedSend_KeepsItsKeyAndItsRequest()
    {
        var key = Guid.NewGuid();
        _storage.Items["hotelpos.draft.5"] = JsonSerializer.Serialize(new WebDraft
        {
            TableId = 5, PendingKey = key, PendingRequest = "{\"tableId\":5}",
            Lines = new[] { new WebDraftLine { MenuItemId = 1, Name = "Idli", UnitPrice = 40m, Quantity = 1 } },
        }, PosJson.Options);

        var migrated = await Store().LoadAsync(DraftKey.DineInNew(Waiter, 5));

        migrated!.PendingKey.Should().Be(key);
        migrated.PendingRequest.Should().Be("{\"tableId\":5}");
        migrated.NeedsReview.Should().BeTrue();
        (await Store().ListAsync(Waiter)).Single().State.Should().Be(DraftState.WaitingForConfirmation);
    }

    [Fact]
    public async Task LegacyAppendDraft_BecomesAnAppendDraftOfThatOrder()
    {
        _storage.Items["hotelpos.draft.5"] = JsonSerializer.Serialize(new WebDraft
        {
            TableId = 5, OrderId = 12, Lines = new[] { new WebDraftLine { MenuItemId = 1, Name = "Idli", UnitPrice = 40m, Quantity = 1 } },
        }, PosJson.Options);

        (await Store().LoadAsync(DraftKey.DineInAppend(Waiter, 5, 12))).Should().NotBeNull();
    }

    [Fact]
    public async Task ACorruptLegacyDraft_IsDroppedNotMigrated()
    {
        _storage.Items["hotelpos.draft.5"] = "{ not json";

        (await Store().ListAsync(Waiter)).Should().BeEmpty();
        _storage.Items.Keys.Should().NotContain(k => k.StartsWith("hotelpos.draft.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheStorageId_NamesUserKindTargetAndLocalId_AndIsSafeAsAFileName()
    {
        var local = Guid.NewGuid();

        var id = DraftKey.Takeaway(Waiter, local).StorageId;

        id.Should().StartWith("7.Takeaway.").And.EndWith(local.ToString("N"));
        DraftKey.DineInNew(Waiter, 5, "a/b?").StorageId.Should().MatchRegex("^[0-9A-Za-z.\\-]+$");
    }

    [Fact]
    public async Task APendingSend_ShowsAsWaitingForConfirmation_AFailedOneShowsItsMessage_AnyOtherIsUnsent()
    {
        var store = Store();
        await store.SaveAsync(Draft(DraftKey.DineInNew(Waiter, 1), "Idli"));
        await store.SaveAsync(Draft(DraftKey.DineInNew(Waiter, 2), "Idli") with { PendingKey = Guid.NewGuid(), PendingRequest = "{}" });
        await store.SaveAsync(Draft(DraftKey.DineInNew(Waiter, 3), "Idli") with { LastError = "Idli is sold out." });

        var states = (await store.ListAsync(Waiter)).ToDictionary(d => d.Key.TableId!.Value);

        states[1].State.Should().Be(DraftState.Unsent);
        states[2].State.Should().Be(DraftState.WaitingForConfirmation);
        states[3].State.Should().Be(DraftState.Failed);
        states[3].Message.Should().Be("Idli is sold out.");
    }
}
