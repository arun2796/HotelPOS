using FluentAssertions;
using HotelPOS.Contracts.Enums;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Drafts;
using Xunit;

namespace HotelPOS.Client.Tests;

public class DraftAndDeviceTests
{
    [Fact]
    public async Task Draft_RoundTrips_PerTable_AndKeepsThePendingKey()
    {
        var store = new DraftStore(new FakeBrowserStorage());
        var key = Guid.NewGuid();
        var draft = new WebDraft
        {
            Key = DraftKey.DineInNew(7, 5),
            TableId = 5,
            Guests = 3,
            PendingKey = key,
            Lines = new[]
            {
                new WebDraftLine { MenuItemId = 11, Name = "Masala Dosa", UnitPrice = 70, Quantity = 2, Notes = "Less oil", ModifierOptionIds = new[] { 3 }, ModifierNames = new[] { "Extra chutney" }, ModifierTotal = 10 },
            },
        };

        await store.SaveAsync(draft);
        var loaded = await store.LoadAsync(DraftKey.DineInNew(7, 5));

        loaded.Should().NotBeNull();
        loaded!.Guests.Should().Be(3);
        loaded.PendingKey.Should().Be(key);
        loaded.Lines.Should().ContainSingle().Which.Should().BeEquivalentTo(draft.Lines[0]);
        loaded.SavedAtUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        (await store.LoadAsync(DraftKey.DineInNew(7, 6))).Should().BeNull();
        (await store.TablesWithDraftsAsync(7)).Should().Equal(5);

        await store.RemoveAsync(DraftKey.DineInNew(7, 5));
        (await store.LoadAsync(DraftKey.DineInNew(7, 5))).Should().BeNull();
    }

    // DRF-002: a slot holding an unconfirmed send is that send's; another screen cannot overwrite or delete it.
    [Fact]
    public async Task GuardedSaveAndRemove_NeverTouchASlotHoldingAnotherScreensPendingKey()
    {
        var store = new DraftStore(new FakeBrowserStorage());
        var (mine, other) = (Guid.NewGuid(), Guid.NewGuid());
        var slot = DraftKey.Takeaway(7, Guid.Empty);
        var pending = new WebDraft { Key = slot, TableId = -1, PendingKey = mine, Lines = new[] { new WebDraftLine { MenuItemId = 1, Name = "Dosa", Quantity = 1 } } };
        await store.SaveAsync(pending);

        (await store.TrySaveAsync(new WebDraft { Key = slot, TableId = -1, PendingKey = null, Lines = new[] { new WebDraftLine { MenuItemId = 2, Name = "Tea", Quantity = 1 } } })).Should().BeFalse();
        (await store.TrySaveAsync(new WebDraft { Key = slot, TableId = -1, PendingKey = other })).Should().BeFalse();
        (await store.TryRemoveAsync(slot)).Should().BeFalse();
        (await store.TryRemoveAsync(slot, resolvedPendingKey: other)).Should().BeFalse();

        var kept = await store.LoadAsync(slot);
        kept!.PendingKey.Should().Be(mine);
        kept.Lines.Should().ContainSingle().Which.Name.Should().Be("Dosa");

        // The owner may update its own slot, and frees it once its own key is resolved.
        (await store.TrySaveAsync(pending with { Guests = 4 })).Should().BeTrue();
        (await store.TrySaveAsync(new WebDraft { Key = slot, TableId = -1, PendingKey = null }, replacesPendingKey: mine)).Should().BeTrue();
        (await store.LoadAsync(slot))!.PendingKey.Should().BeNull();
        (await store.TryRemoveAsync(slot)).Should().BeTrue();
        (await store.LoadAsync(slot)).Should().BeNull();
    }

    [Fact]
    public async Task CorruptDraft_IsDropped_NotThrown()
    {
        var storage = new FakeBrowserStorage();
        var corrupt = "hotelpos.draft2." + DraftKey.DineInNew(3, 7).StorageId;
        storage.Items[corrupt] = "{ not json";

        var loaded = await new DraftStore(storage).LoadAsync(DraftKey.DineInNew(3, 7));

        loaded.Should().BeNull();
        storage.Items.Should().NotContainKey(corrupt);
    }

    [Fact]
    public async Task DeviceName_IsGeneratedOncePerType_AndFollowsTheTerminalNameRules()
    {
        var device = new DeviceIdentity(new FakeBrowserStorage(), new FakeClientHost());

        var first = await device.GetOrCreateNameAsync(DeviceType.Waiter);
        var again = await device.GetOrCreateNameAsync(DeviceType.Waiter);
        var kitchen = await device.GetOrCreateNameAsync(DeviceType.Kitchen);

        first.Should().MatchRegex("^WEB-WAITER-[0-9A-F]{6}$").And.Be(again);
        kitchen.Should().MatchRegex("^WEB-KITCHEN-[0-9A-F]{6}$").And.NotBe(first);
        first.Length.Should().BeLessThanOrEqualTo(50);
    }

    [Fact]
    public async Task PreferredType_DefaultsToWaiter_AndIsRemembered()
    {
        var device = new DeviceIdentity(new FakeBrowserStorage(), new FakeClientHost());

        (await device.GetPreferredTypeAsync()).Should().Be(DeviceType.Waiter);
        await device.SetPreferredTypeAsync(DeviceType.Kitchen);
        (await device.GetPreferredTypeAsync()).Should().Be(DeviceType.Kitchen);
    }
}
