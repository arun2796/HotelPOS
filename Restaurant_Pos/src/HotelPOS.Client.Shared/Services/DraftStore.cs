using System.Text.Json;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;

namespace HotelPOS.Client.Services;

public sealed record WebDraftLine
{
    public int MenuItemId { get; init; }

    public string Name { get; init; } = string.Empty;

    public decimal UnitPrice { get; init; }

    public int Quantity { get; init; } = 1;

    public string? Notes { get; init; }

    public IReadOnlyList<int> ModifierOptionIds { get; init; } = Array.Empty<int>();

    public IReadOnlyList<string> ModifierNames { get; init; } = Array.Empty<string>();

    public decimal ModifierTotal { get; init; }

    /// <summary>Optional, so drafts saved before parcel and seats existed still load (not parcel, whole table).</summary>
    public bool IsParcel { get; init; }

    public string? SeatCode { get; init; }

    public int? ChairId { get; init; }

    public int? ChairNumber { get; init; }

    // Client UAT 2026-12-10: the chairs the dish is served to (optional: older drafts have none, or ChairId alone).
    public IReadOnlyList<int> ServingChairIds { get; init; } = Array.Empty<int>();

    public string? ServingLabel { get; init; }

    public decimal PackagingCharge { get; init; }

    /// <summary>Optional, so drafts saved before portions existed still load (they then need a portion chosen on a multi-portion item).</summary>
    public int? PortionId { get; init; }

    public string? PortionName { get; init; }

    public decimal? PortionQuantity { get; init; }

    public string? PortionUnit { get; init; }
}

/// <summary>
/// An unsent order kept on this device, the browser twin of the desktop LocalDraft. <see cref="Key"/> says which one it is
/// (user, kind, target); a draft saved before Phase 6 has no key and is moved into a keyed slot the first time it is read.
/// </summary>
public sealed record WebDraft
{
    /// <summary>Which draft this is. Null only on a draft saved before Phase 6 (migrated on first read).</summary>
    public DraftKey? Key { get; init; }

    public int TableId { get; init; }

    /// <summary>Table code and order number as the waiter knows them, so the draft list can name the draft without a server call.</summary>
    public string? TableCode { get; init; }

    public int? OrderNumber { get; init; }

    public int? OrderId { get; init; }

    public int Guests { get; init; } = 1;

    /// <summary>Optional, so drafts saved before they existed still load (dine-in).</summary>
    public OrderType OrderType { get; init; } = OrderType.DineIn;

    public string? BillLetter { get; init; }

    public IReadOnlyList<int> ChairIds { get; init; } = Array.Empty<int>();

    /// <summary>Delivery details travel with the cart (RT-010): a reload no longer loses the customer.</summary>
    public string? CustomerName { get; init; }

    public string? CustomerPhone { get; init; }

    public string? DeliveryAddress { get; init; }

    public string? DeliveryNotes { get; init; }

    /// <summary>Order-level kitchen note (Phase 21 W4). Optional, so drafts saved before it exist still load.</summary>
    public string? Notes { get; init; }

    public IReadOnlyList<WebDraftLine> Lines { get; init; } = Array.Empty<WebDraftLine>();

    /// <summary>The Idempotency-Key of the pending send, kept so a retry after a reload reuses it.</summary>
    public Guid? PendingKey { get; init; }

    /// <summary>The exact request body (JSON) of the unconfirmed send, stored before it leaves the phone so a retry sends the identical request (RT-001).</summary>
    public string? PendingRequest { get; init; }

    /// <summary>True when <see cref="PendingRequest"/> is an append to an existing order, false when it creates one.</summary>
    public bool PendingIsAppend { get; init; }

    /// <summary>True when the cart edits a held order (a server draft): sent with ReplaceItems + Submit, never Append (ORD-003).</summary>
    public bool EditsHeldOrder { get; init; }

    /// <summary>The table's occupancy stamp when the draft was started (DRF-005); a different stamp later means a different party. Null on older drafts and for takeaway.</summary>
    public string? OccupancyStamp { get; init; }

    /// <summary>Which operation <see cref="PendingKey"/> belongs to. Older drafts have none stored and read as a send.</summary>
    public PendingSendKind PendingKind { get; init; } = PendingSendKind.Send;

    /// <summary>Why the last send was refused for good (shown in the draft list); the cart is kept.</summary>
    public string? LastError { get; init; }

    /// <summary>A draft that was moved from the pre-Phase 6 format: shown with "Recovered draft — check before sending" until the waiter changes or sends it.</summary>
    public bool NeedsReview { get; init; }

    public DateTime SavedAtUtc { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public DraftState State => PendingKey is not null ? DraftState.WaitingForConfirmation : LastError is not null ? DraftState.Failed : DraftState.Unsent;
}

/// <summary>The unsent orders on this phone, one slot per draft key (DRF-001): user, kind, table / bill / order / local id.</summary>
public sealed class DraftStore
{
    // Drafts saved before Phase 6 used "hotelpos.draft.<tableId>" (-1 takeaway, -2 delivery); they are moved on first read.
    private const string LegacyPrefix = "hotelpos.draft.";
    private const string Prefix = "hotelpos.draft2.";
    private readonly IBrowserStorage _storage;

    public DraftStore(IBrowserStorage storage)
    {
        _storage = storage;
    }

    private static string SlotOf(DraftKey key) => Prefix + key.StorageId;

    public async ValueTask<WebDraft?> LoadAsync(DraftKey key)
    {
        await MigrateLegacyAsync(key.UserId);
        return await ReadAsync(SlotOf(key));
    }

    /// <summary>The user's drafts, newest first. Another user's drafts are never in the list.</summary>
    public async ValueTask<IReadOnlyList<DraftSummary>> ListAsync(int userId)
    {
        await MigrateLegacyAsync(userId);
        var list = new List<DraftSummary>();
        foreach (var slot in await _storage.KeysAsync(Prefix + DraftKey.UserPrefix(userId)))
        {
            if (await ReadAsync(slot) is { Key: { } key } draft && key.UserId == userId)
            {
                list.Add(new DraftSummary(key, draft.State, draft.Lines.Sum(l => l.Quantity), draft.TableCode, draft.OrderNumber, draft.SavedAtUtc, draft.NeedsReview, draft.LastError, draft.PendingKey));
            }
        }

        return list.OrderByDescending(d => d.SavedAtUtc).ToList();
    }

    public async ValueTask<IReadOnlyList<int>> TablesWithDraftsAsync(int userId) =>
        (await ListAsync(userId)).Where(d => d.Key.IsForTable).Select(d => d.Key.TableId!.Value).Distinct().ToList();

    public ValueTask SaveAsync(WebDraft draft) =>
        _storage.SetAsync(SlotOf(draft.Key ?? throw new ArgumentException("A draft needs its key.", nameof(draft))),
            JsonSerializer.Serialize(draft with { SavedAtUtc = DateTime.UtcNow }, PosJson.Options));

    public ValueTask RemoveAsync(DraftKey key) => _storage.RemoveAsync(SlotOf(key));

    // The guarded pair is what the order builder uses. A slot whose draft holds an unconfirmed send (a PendingKey) belongs
    // to that send: another screen sharing the slot (the same table and bill letter, or the same order) may neither overwrite nor delete
    // it, or the key is lost and re-sending creates a second order (DRF-002). Returns false when the write was refused.
    // replacesPendingKey: the caller's own key, just resolved (confirmed or definitively refused), which frees the slot.
    public async ValueTask<bool> TrySaveAsync(WebDraft draft, Guid? replacesPendingKey = null)
    {
        var existing = await ReadAsync(SlotOf(draft.Key!));
        if (existing?.PendingKey is { } held && held != draft.PendingKey && held != replacesPendingKey)
        {
            return false;
        }

        await SaveAsync(draft);
        return true;
    }

    public async ValueTask<bool> TryRemoveAsync(DraftKey key, Guid? resolvedPendingKey = null)
    {
        var existing = await ReadAsync(SlotOf(key));
        if (existing?.PendingKey is { } held && held != resolvedPendingKey)
        {
            return false;
        }

        await RemoveAsync(key);
        return true;
    }

    private async ValueTask<WebDraft?> ReadAsync(string slot)
    {
        var json = await _storage.GetAsync(slot);
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<WebDraft>(json, PosJson.Options);
        }
        catch (JsonException)
        {
            await _storage.RemoveAsync(slot);
            return null;
        }
    }

    // Moves every pre-Phase 6 draft into a keyed slot of this user, marked NeedsReview. The new slot is written before the old one is
    // removed, so an unconfirmed send (its PendingKey and request) is never lost on the way.
    private async ValueTask MigrateLegacyAsync(int userId)
    {
        foreach (var slot in await _storage.KeysAsync(LegacyPrefix))
        {
            if (!int.TryParse(slot[LegacyPrefix.Length..], out var legacyId))
            {
                continue;
            }

            WebDraft? old;
            try
            {
                var json = await _storage.GetAsync(slot);
                old = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<WebDraft>(json, PosJson.Options);
            }
            catch (JsonException)
            {
                old = null;
            }

            if (old is not null)
            {
                var key = DraftKey.FromLegacy(userId, legacyId, old.OrderId);
                var type = key.Kind == DraftKind.Delivery ? OrderType.Delivery : key.TableId is null ? OrderType.Takeaway : OrderType.DineIn;
                if (await _storage.GetAsync(SlotOf(key)) is null)
                {
                    await SaveAsync(old with { Key = key, TableId = key.TableId ?? 0, OrderType = type, NeedsReview = true });
                }
            }

            await _storage.RemoveAsync(slot);
        }
    }
}
