using System.IO;
using System.Text.Json;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Desktop.Services.Configuration;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Desktop.Services.Orders;

public enum OrderBuilderMode
{
    NewOrder,
    EditDraft,
    AppendItems,
}

public sealed record DraftLine
{
    public int MenuItemId { get; init; }
    public string Name { get; init; } = string.Empty;
    public decimal UnitPrice { get; init; }
    public int Quantity { get; init; } = 1;
    public string? Notes { get; init; }
    public IReadOnlyList<int> ModifierOptionIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> ModifierNames { get; init; } = Array.Empty<string>();
    public decimal ModifierTotal { get; init; }

    // Parcel (packed to take away; the item's packaging charge is added) and the seat the dish is for ("4A").
    public bool IsParcel { get; init; }
    public decimal PackagingCharge { get; init; }
    public string? SeatCode { get; init; }

    // The portion ordered (Quarter, Half...). Optional, so drafts saved before portions existed still load.
    public int? PortionId { get; init; }
    public string? PortionName { get; init; }
    public decimal? PortionQuantity { get; init; }
    public string? PortionUnit { get; init; }
}

public sealed record LocalDraft
{
    // Which draft this is: signed-in user, kind, target (DRF-001/004/007). Null only on a draft saved before Phase 6, which is
    // moved into a keyed file the first time it is read.
    public DraftKey? Key { get; init; }

    public int TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public OrderBuilderMode Mode { get; init; }
    public int? OrderId { get; init; }
    public int? OrderNumber { get; init; }
    public int GuestCount { get; init; }
    public string? Notes { get; init; }

    // Takeaway and delivery carry their customer with the cart (RT-010); optional, so drafts saved before they existed still load.
    public OrderType OrderType { get; init; } = OrderType.DineIn;
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public string? DeliveryAddress { get; init; }
    public string? DeliveryNotes { get; init; }

    // Kept until the server gives a definitive answer, so a retry can never create a second order.
    public Guid? PendingKey { get; init; }

    // The exact request of the unconfirmed send (JSON of CreateOrderRequest or AppendOrderItemsRequest), stored with its key before it leaves the
    // terminal so a retry sends the identical body; and which operation the key belongs to (RT-002).
    public string? PendingRequest { get; init; }
    public bool PendingIsAppend { get; init; }
    public PendingSendKind PendingKind { get; init; } = PendingSendKind.Send;

    // Why the last send was refused for good (shown in the draft list); the items are kept.
    public string? LastError { get; init; }

    // Moved from the pre-Phase 6 format: shown as "Recovered draft - check before sending" until the waiter changes or sends it.
    public bool NeedsReview { get; init; }

    // The table's occupancy stamp when the draft was started (DRF-005); a different stamp later means a different party.
    public string? OccupancyStamp { get; init; }

    public IReadOnlyList<DraftLine> Lines { get; init; } = Array.Empty<DraftLine>();
    public DateTime SavedAtUtc { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public DraftState State => PendingKey is not null ? DraftState.WaitingForConfirmation : LastError is not null ? DraftState.Failed : DraftState.Unsent;
}

public interface ILocalDraftStore
{
    LocalDraft? Load(DraftKey key);

    /// <summary>The user's drafts, newest first. Another user's drafts are never in the list.</summary>
    IReadOnlyList<DraftSummary> List(int userId);

    /// <summary>True when the user has an unsent new-order draft for this table (the table shows "Resume order").</summary>
    bool HasDraftForTable(int userId, int tableId);

    void Save(LocalDraft draft);

    void Delete(DraftKey key);

    // The guarded pair the order builder uses: a slot whose draft holds an unconfirmed send (a PendingKey) belongs to that
    // send. Another screen sharing the slot may neither overwrite nor delete it, or the key is lost and re-sending creates
    // a second order (DRF-002). Both return false when refused; replacesPendingKey / resolvedPendingKey is the caller's own
    // key, just confirmed or definitively refused, which frees the slot.
    bool TrySave(LocalDraft draft, Guid? replacesPendingKey = null);

    bool TryDelete(DraftKey key, Guid? resolvedPendingKey = null);
}

public sealed class LocalDraftStore : ILocalDraftStore
{
    private readonly string _directory;
    private readonly ILogger<LocalDraftStore> _logger;

    public LocalDraftStore(AppPaths paths, ILogger<LocalDraftStore> logger)
    {
        _directory = Path.Combine(paths.UserDataDirectory, "drafts");
        _logger = logger;
    }

    public LocalDraft? Load(DraftKey key)
    {
        MigrateLegacy(key.UserId);
        return Read(PathFor(key));
    }

    public IReadOnlyList<DraftSummary> List(int userId)
    {
        MigrateLegacy(userId);
        if (!Directory.Exists(_directory))
        {
            return Array.Empty<DraftSummary>();
        }

        var list = new List<DraftSummary>();
        foreach (var file in Directory.GetFiles(_directory, DraftKey.UserPrefix(userId) + "*.json"))
        {
            if (Read(file) is { Key: { } key } draft && key.UserId == userId)
            {
                list.Add(new DraftSummary(key, draft.State, draft.Lines.Sum(l => l.Quantity), draft.TableCode, draft.OrderNumber, draft.SavedAtUtc, draft.NeedsReview, draft.LastError, draft.PendingKey));
            }
        }

        return list.OrderByDescending(d => d.SavedAtUtc).ToList();
    }

    public bool HasDraftForTable(int userId, int tableId) =>
        List(userId).Any(d => d.Key.Kind == DraftKind.DineInNew && d.Key.TableId == tableId);

    public void Save(LocalDraft draft)
    {
        var key = draft.Key ?? throw new ArgumentException("A draft needs its key.", nameof(draft));
        Directory.CreateDirectory(_directory);
        var path = PathFor(key);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(draft with { SavedAtUtc = DateTime.UtcNow }, PosJson.Options));
        File.Move(temp, path, overwrite: true);
    }

    public void Delete(DraftKey key)
    {
        var path = PathFor(key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public bool TrySave(LocalDraft draft, Guid? replacesPendingKey = null)
    {
        if (Read(PathFor(draft.Key ?? throw new ArgumentException("A draft needs its key.", nameof(draft))))?.PendingKey is { } held
            && held != draft.PendingKey && held != replacesPendingKey)
        {
            return false;
        }

        Save(draft);
        return true;
    }

    public bool TryDelete(DraftKey key, Guid? resolvedPendingKey = null)
    {
        if (Read(PathFor(key))?.PendingKey is { } held && held != resolvedPendingKey)
        {
            return false;
        }

        Delete(key);
        return true;
    }

    private string PathFor(DraftKey key) => Path.Combine(_directory, key.StorageId + ".json");

    private LocalDraft? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<LocalDraft>(File.ReadAllText(path), PosJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _logger.LogWarning(ex, "Ignoring unreadable draft {Path}", path);
            return null;
        }
    }

    // Drafts saved before Phase 6 are "table-<id>.json" (-1 takeaway, -2 delivery). Each is moved into a keyed file of this user and
    // marked NeedsReview. The new file is written before the old one goes, so an unconfirmed send (its PendingKey) is never lost on the way.
    private void MigrateLegacy(int userId)
    {
        if (!Directory.Exists(_directory))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(_directory, "table-*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(file)["table-".Length..];
            if (!int.TryParse(name, out var legacyId))
            {
                continue;
            }

            var old = Read(file);
            if (old is not null)
            {
                var key = DraftKey.FromLegacy(userId, legacyId, old.OrderId);
                if (!File.Exists(PathFor(key)))
                {
                    var type = key.Kind == DraftKind.Delivery ? OrderType.Delivery : key.TableId is null ? OrderType.Takeaway : OrderType.DineIn;
                    Save(old with { Key = key, TableId = key.TableId ?? 0, OrderType = type, NeedsReview = true });
                }
            }

            File.Delete(file);
        }
    }
}
