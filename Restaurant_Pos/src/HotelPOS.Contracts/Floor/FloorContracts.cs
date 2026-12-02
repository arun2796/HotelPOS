using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Floor;

public sealed record SectionDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public bool IsActive { get; init; }

    public int TableCount { get; init; }
}

public sealed record CreateSectionRequest
{
    public string Name { get; init; } = string.Empty;
    public int SortOrder { get; init; }
}

public sealed record UpdateSectionRequest
{
    public string Name { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed record TableDto
{
    public int Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string? Name { get; init; }
    public int SectionId { get; init; }
    public string SectionName { get; init; } = string.Empty;
    public int Capacity { get; init; }
    public TableStatus Status { get; init; }
    public int? GuestCount { get; init; }
    public DateTime? OccupiedAtUtc { get; init; }

    // Which party the table is serving (Phase 6, DRF-005): "o<ticks>" from the moment it became occupied (stable while groups come and go), "f<ticks>" from
    // the last change while it is free. A draft remembers the stamp it was started under; a different stamp means a different party. Opaque to clients.
    public string OccupancyStamp { get; init; } = string.Empty;
    public bool IsActive { get; init; }

    public int? CurrentOrderId { get; init; }

    public int? CurrentOrderNumber { get; init; }

    // Running amount of the table's open order (items before tax and discounts), shown on the cashier's tile.
    public decimal? CurrentOrderTotal { get; init; }

    // Merge: a companion table points at the primary table whose party it joined; the primary lists its companions.
    public int? MergedIntoTableId { get; init; }
    public string? MergedIntoTableCode { get; init; }
    public IReadOnlyList<string> MergedTableCodes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<int> MergedTableIds { get; init; } = Array.Empty<int>();

    // Joined tables (Phase 5, MT3): the group the table sits in, the codes of all its tables (primary first), whether this is the primary,
    // and the number of the shared order (null where the viewer may not see it). Every table keeps its own capacity, chairs and counts.
    public int? TableGroupId { get; init; }
    public IReadOnlyList<string> GroupTableCodes { get; init; } = Array.Empty<string>();
    public bool IsGroupPrimary { get; init; }
    public int? GroupOrderNumber { get; init; }

    // "G3 · #1001 · with T02": the link mark of a joined table, the same text on the map tile, the card and the details. Empty for a table on its own.
    [System.Text.Json.Serialization.JsonIgnore]
    public string JoinBadgeText => FormatJoinBadge(TableGroupId, GroupOrderNumber, Code, GroupTableCodes);

    public static string FormatJoinBadge(int? groupId, int? orderNumber, string ownCode, IReadOnlyList<string> groupCodes)
    {
        if (groupId is null)
        {
            return string.Empty;
        }

        var others = groupCodes.Where(c => !string.Equals(c, ownCode, StringComparison.OrdinalIgnoreCase)).ToList();
        return $"G{groupId}" + (orderNumber is { } n ? $" · #{n}" : string.Empty) + (others.Count > 0 ? $" · with {string.Join(", ", others)}" : string.Empty);
    }

    // The seat codes of this table ("4A".."4D"), limited by its capacity.
    public IReadOnlyList<string> SeatCodes { get; init; } = Array.Empty<string>();

    public Reservations.ReservationSummaryDto? UpcomingReservation { get; init; }

    // Floor-plan geometry in layout units (px at 100%); all null until the table is placed.
    public int? PosX { get; init; }
    public int? PosY { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public TableShape? Shape { get; init; }
    public int? Rotation { get; init; }

    // HPOS-F007 / HPOS-F008: Table -> Bill Letter -> Chair Seating metadata (additive for existing clients).
    public int SortOrder { get; init; }
    public IReadOnlyList<ChairDto> Chairs { get; init; } = Array.Empty<ChairDto>();
    public IReadOnlyList<BillLetterDto> BillLetters { get; init; } = Array.Empty<BillLetterDto>();
    public IReadOnlyList<string> AvailableBillLetters => BillLetters.Where(b => b.State == BillLetterState.Free).Select(b => b.Letter).ToList();

    // Customer groups (bill letters) currently seated on this table, mine or someone else's.
    public int ActiveGroupCount => BillLetters.Count(b => b.State != BillLetterState.Free);

    // With several groups there is no such thing as "the table's order" (CurrentOrderId is only the oldest group's):
    // clients must not open it by default, or the waiter works on another customer's bill (FLR-001).
    public bool HasSeveralGroups => ActiveGroupCount > 1;
    public decimal? RunningBillTotal { get; init; }
    public bool IsJoined => MergedIntoTableId is not null || MergedTableCodes.Count > 0;
    public int OccupiedChairCount => Chairs.Count(c => c.Status is ChairStatus.Occupied or ChairStatus.AwaitingBill or ChairStatus.PaidSeated);
    public int TotalChairCount => Chairs.Count > 0 ? Chairs.Count : Capacity;
    public string OccupancyLabel => $"{Code} {OccupiedChairCount}/{TotalChairCount}";

    // "3/4 seated · A B": how many chairs are taken and which bills sit here (letters of the groups, masked like BillLetters). A table nobody sits at says "0/4 seated".
    [System.Text.Json.Serialization.JsonIgnore]
    public string SeatedSummary => SummarizeSeating(Chairs, BillLetters, Capacity);

    // Shared by the Android card and the desktop tile (which keeps its chairs and letters between events). Letters: the bills of the groups
    // plus the letter any occupied chair carries, so a chair event that arrives before the next table read still shows its bill.
    public static string SummarizeSeating(IReadOnlyList<ChairDto> chairs, IReadOnlyList<BillLetterDto> billLetters, int capacity)
    {
        var inUse = chairs.Where(c => c.Status is ChairStatus.Occupied or ChairStatus.AwaitingBill or ChairStatus.PaidSeated).ToList();
        var letters = billLetters.Where(b => b.State != BillLetterState.Free).Select(b => b.Letter)
            .Concat(inUse.Where(c => !string.IsNullOrWhiteSpace(c.BillLetter)).Select(c => c.BillLetter!))
            .Distinct(StringComparer.Ordinal).OrderBy(l => l, StringComparer.Ordinal).ToList();
        var total = chairs.Count > 0 ? chairs.Count : capacity;
        return $"{inUse.Count}/{total} seated" + (letters.Count > 0 ? " · " + string.Join(" ", letters) : string.Empty);
    }

    public string RowVersion { get; init; } = string.Empty;
}

public sealed record TableMapDto
{
    public IReadOnlyList<TableMapSectionDto> Sections { get; init; } = Array.Empty<TableMapSectionDto>();

    public DateTime ServerTimeUtc { get; init; }
}

public sealed record TableMapSectionDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public bool IsActive { get; init; }
    public IReadOnlyList<TableDto> Tables { get; init; } = Array.Empty<TableDto>();
}

public sealed record TableOrderSummaryDto
{
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public OrderStatus Status { get; init; }
    public string WaiterName { get; init; } = string.Empty;
    public int ItemCount { get; init; }
}

public sealed record TableDetailDto
{
    public TableDto Table { get; init; } = new();

    public TableOrderSummaryDto? CurrentOrder { get; init; }

    public DateTime ServerTimeUtc { get; init; }
}

public sealed record CreateTableRequest
{
    public string Code { get; init; } = string.Empty;
    public string? Name { get; init; }
    public int SectionId { get; init; }
    public int Capacity { get; init; }
    public int? SortOrder { get; init; }
    public bool? IsActive { get; init; }
}

public sealed record UpdateTableRequest
{
    public string Code { get; init; } = string.Empty;
    public string? Name { get; init; }
    public int SectionId { get; init; }
    public int Capacity { get; init; }
    public int? ChairCount { get; init; }
    public int? SortOrder { get; init; }
    public bool IsActive { get; init; } = true;
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record OccupyTableRequest
{
    public int GuestCount { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

// The captain merges a companion table into the table the party sits at (a party of ten on a 6-seater and a 4-seater).
public sealed record MergeTablesRequest
{
    public int CompanionTableId { get; init; }
}

public static class FloorLimits
{
    public const int CodeMaxLength = 10;
    public const int NameMaxLength = 100;
    public const int MinCapacity = 1;
    public const int MaxCapacity = 50;
    public const int MinGuests = 1;
    public const int MaxGuests = 99;
    public const int MaxSortOrder = 9999;
}
