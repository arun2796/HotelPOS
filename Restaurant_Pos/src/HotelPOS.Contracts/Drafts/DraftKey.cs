namespace HotelPOS.Contracts.Drafts;

/// <summary>What an unsent order on this device is for. One kind per way of starting an order.</summary>
public enum DraftKind
{
    /// <summary>A new dine-in order for a table (and optionally a bill letter or table group).</summary>
    DineInNew = 1,

    /// <summary>More items for an order that already exists (dine-in or counter).</summary>
    DineInAppend = 2,

    Takeaway = 3,

    Delivery = 4,
}

/// <summary>
/// Which unsent order a local draft is (Phase 6, DRF-001/004/007): the signed-in user, the kind, and the target. Two customers at the
/// counter, two bills on one table, or two orders being added to never share a slot, and another user's drafts are never visible.
/// <see cref="LocalId"/> is a fresh value per "New takeaway" / "New delivery"; for the other kinds it is <see cref="Guid.Empty"/>
/// (the table, bill letter or order id already say which draft it is).
/// </summary>
public sealed record DraftKey(int UserId, DraftKind Kind, int? TableId, int? TableGroupId, string? BillLetter, int? OrderId, Guid LocalId)
{
    /// <summary>The same text on both clients: the Android storage key suffix and the desktop file name (without extension). Starts with the user id.</summary>
    public string StorageId => $"{UserId}.{Kind}.{TableId}.{TableGroupId}.{Safe(BillLetter)}.{OrderId}.{LocalId:N}";

    /// <summary>Every draft of one user starts with this (the trailing dot keeps user 1 apart from user 12).</summary>
    public static string UserPrefix(int userId) => $"{userId}.";

    public static DraftKey DineInNew(int userId, int tableId, string? billLetter = null, int? tableGroupId = null) =>
        new(userId, DraftKind.DineInNew, tableId, tableGroupId, string.IsNullOrWhiteSpace(billLetter) ? null : billLetter.Trim().ToUpperInvariant(), null, Guid.Empty);

    public static DraftKey DineInAppend(int userId, int? tableId, int orderId) =>
        new(userId, DraftKind.DineInAppend, tableId, null, null, orderId, Guid.Empty);

    public static DraftKey Takeaway(int userId, Guid localId) => new(userId, DraftKind.Takeaway, null, null, null, null, localId);

    public static DraftKey Delivery(int userId, Guid localId) => new(userId, DraftKind.Delivery, null, null, null, null, localId);

    /// <summary>True for the kinds that belong to a table (the table card shows "Resume order").</summary>
    public bool IsForTable => Kind is DraftKind.DineInNew or DraftKind.DineInAppend && TableId is > 0;

    /// <summary>
    /// Where a draft saved before Phase 6 goes: those were keyed by one number, the table id (-1 = every takeaway, -2 = every delivery).
    /// Takeaway and delivery get a new <see cref="LocalId"/>; a draft that was an append becomes an append draft of that order.
    /// </summary>
    public static DraftKey FromLegacy(int userId, int slot, int? orderId)
    {
        if (orderId is { } order)
        {
            return DineInAppend(userId, slot > 0 ? slot : null, order);
        }

        return slot switch
        {
            > 0 => DineInNew(userId, slot),
            -2 => Delivery(userId, Guid.NewGuid()),
            _ => Takeaway(userId, Guid.NewGuid()),
        };
    }

    // The id ends up in a file name and a storage key: letters and digits only.
    private static string Safe(string? value) =>
        string.IsNullOrEmpty(value) ? string.Empty : new string(value.Where(char.IsAsciiLetterOrDigit).ToArray());
}

/// <summary>What the draft list tells the waiter about one draft (DRF-006).</summary>
public enum DraftState
{
    /// <summary>Only on this device; nothing was sent.</summary>
    Unsent = 1,

    /// <summary>A send left the device and the answer was lost: the order may exist. Retry with the same key, or check.</summary>
    WaitingForConfirmation = 2,

    /// <summary>The server refused the last send for a definite reason (shown); the items are kept.</summary>
    Failed = 3,
}

/// <summary>One row of the draft list on either client.</summary>
public sealed record DraftSummary(
    DraftKey Key,
    DraftState State,
    int ItemCount,
    string? TableCode,
    int? OrderNumber,
    DateTime SavedAtUtc,
    bool NeedsReview,
    string? Message,
    Guid? PendingKey)
{
    /// <summary>"Takeaway", "Delivery", "T05 · Bill A", "T05 · Add more items (order #12)".</summary>
    public string Title => DraftTerms.Title(this);

    public string StateText => DraftTerms.StateText(State);
}

/// <summary>The words both clients use (Phase 6 global constraint).</summary>
public static class DraftTerms
{
    public const string AddMoreItems = "Add more items";
    public const string HeldOrder = "Held order";
    public const string UnsentDraft = "Unsent draft";
    public const string WaitingForConfirmation = "Waiting for confirmation";
    public const string Failed = "Failed";
    public const string NeedsReview = "Recovered draft — check before sending";

    public static string StateText(DraftState state) => state switch
    {
        DraftState.WaitingForConfirmation => WaitingForConfirmation,
        DraftState.Failed => Failed,
        _ => UnsentDraft,
    };

    public static string Title(DraftSummary draft)
    {
        var table = string.IsNullOrWhiteSpace(draft.TableCode) ? (draft.Key.TableId is { } id ? $"Table {id}" : null) : draft.TableCode;
        return draft.Key.Kind switch
        {
            DraftKind.Takeaway => "Takeaway",
            DraftKind.Delivery => "Delivery",
            DraftKind.DineInAppend => $"{(table is null ? string.Empty : table + " · ")}{AddMoreItems} (order #{draft.OrderNumber ?? draft.Key.OrderId})",
            _ => (table ?? "New order") + (string.IsNullOrEmpty(draft.Key.BillLetter) ? string.Empty : $" · Bill {draft.Key.BillLetter}"),
        };
    }
}

/// <summary>Which operation an unconfirmed send belongs to (RT-002): Hold and Send never share an idempotency key.</summary>
public enum PendingSendKind
{
    /// <summary>The order is to be sent to the kitchen (Submit = true), or items are appended.</summary>
    Send = 0,

    /// <summary>The cart is being saved as a held order on the server (Submit = false).</summary>
    Hold = 1,
}
