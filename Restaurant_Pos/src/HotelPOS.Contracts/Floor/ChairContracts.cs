using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Floor;

public enum BillLetterState
{
    Free = 0,
    Mine = 1,
    Locked = 2,
}

public sealed record BillLetterDto
{
    public string Letter { get; init; } = string.Empty;
    public BillLetterState State { get; init; }
    public int? OrderId { get; init; }
    public int? OrderNumber { get; init; }
    public int? WaiterId { get; init; }
    public string? WaiterName { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
}

public sealed record ChairDto
{
    public int Id { get; init; }
    public int TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public int Number { get; init; }
    public ChairStatus Status { get; init; }
    public string? BillLetter { get; init; }
    public int? ActiveOrderId { get; init; }
    public int? ActiveOrderNumber { get; init; }
    public int? WaiterId { get; init; }
    public string? WaiterName { get; init; }
    public int? ReservationId { get; init; }
    public string? ReservationName { get; init; }
    public string RowVersion { get; init; } = string.Empty;

    // "T01-C3": the table code qualifies the number, so two tables of a joined group never show the same label (FLR-005).
    [System.Text.Json.Serialization.JsonIgnore]
    public string Label => LabelFor(TableCode, Number);

    public static string LabelFor(string tableCode, int number) => string.IsNullOrEmpty(tableCode) ? $"C{number}" : $"{tableCode}-C{number}";

    public static ChairPickerShape ShapeForCount(int chairCount) => chairCount switch
    {
        5 => ChairPickerShape.Round,
        >= 8 => ChairPickerShape.Long,
        _ => ChairPickerShape.Rectangle,
    };

    public static string StatusLabel(ChairStatus status) => status switch
    {
        ChairStatus.Free => "Free",
        ChairStatus.Occupied => "Occupied",
        ChairStatus.AwaitingBill => "Awaiting Bill",
        ChairStatus.Cleaning => "Cleaning",
        ChairStatus.Reserved => "Reserved",
        ChairStatus.PaidSeated => "Paid, still seated",
        _ => status.ToString(),
    };
}

public sealed record OrderChairDto
{
    public int Id { get; init; }
    public int OrderId { get; init; }
    public int ChairId { get; init; }
    public int ChairNumber { get; init; }
    public int TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    public DateTime AssignedAtUtc { get; init; }
    public DateTime? ReleasedAtUtc { get; init; }
}

public sealed record TableJoinDto
{
    public int Id { get; init; }
    public int PrimaryTableId { get; init; }
    public string PrimaryTableCode { get; init; } = string.Empty;
    public int? ParentOrderId { get; init; }
    public IReadOnlyList<int> TableIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> TableCodes { get; init; } = Array.Empty<string>();
    public bool IsActive { get; init; }
    public DateTime JoinedAtUtc { get; init; }
}

public sealed record WaitlistEntryDto
{
    public int Id { get; init; }
    public string CustomerName { get; init; } = string.Empty;
    public string CustomerPhone { get; init; } = string.Empty;
    public int GuestCount { get; init; }
    public string? Notes { get; init; }
    public bool IsWaiting { get; init; }
    public int? AssignedTableId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

public sealed record CreateTableOrderRequest
{
    public string? BillLetter { get; init; }
    public IReadOnlyList<int> ChairIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public int GuestCount { get; init; } = 1;
    public string? Notes { get; init; }
    public IReadOnlyList<Orders.OrderItemInput> Items { get; init; } = Array.Empty<Orders.OrderItemInput>();
    public bool Submit { get; init; }
}

public sealed record AssignOrderChairsRequest
{
    public IReadOnlyList<int> ChairIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public int? GuestCount { get; init; }
}

public enum SplitOrderMode
{
    ByChair = 1,
    EqualShare = 2,
    SelectedItems = 3,
}

public sealed record SplitOrderRequest
{
    public SplitOrderMode Mode { get; init; } = SplitOrderMode.ByChair;
    public int Parts { get; init; } = 2;
    public IReadOnlyList<int> SelectedItemIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> SelectedChairIds { get; init; } = Array.Empty<int>();
}

public sealed record SplitOrderResponseDto
{
    public Orders.OrderDetailDto SourceOrder { get; init; } = new();
    public IReadOnlyList<Orders.OrderDetailDto> ChildOrders { get; init; } = Array.Empty<Orders.OrderDetailDto>();
}

public sealed record MergeOrdersRequest
{
    public int TargetOrderId { get; init; }
    public int SourceOrderId { get; init; }
}

public sealed record MoveOrderRequest
{
    public int TargetTableId { get; init; }
    public IReadOnlyList<int> TargetChairIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> TargetChairNumbers { get; init; } = Array.Empty<int>();

    // The order version the caller saw: another terminal changing the order first makes the move a conflict (FLR-008).
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record JoinTablesRequest
{
    public int PrimaryTableId { get; init; }
    public IReadOnlyList<int> TableIds { get; init; } = Array.Empty<int>();
}

public sealed record UnjoinTablesRequest
{
    public int PrimaryTableId { get; init; }
}

public sealed record CreateWaitlistRequest
{
    public string CustomerName { get; init; } = string.Empty;
    public string CustomerPhone { get; init; } = string.Empty;
    public int GuestCount { get; init; } = 2;
    public string? Notes { get; init; }
}

public sealed record SeatWaitlistRequest
{
    public int TableId { get; init; }
}

public sealed record MarkChairsCleanRequest
{
    public IReadOnlyList<int> ChairIds { get; init; } = Array.Empty<int>();
}

// One call changes a group chairs (FLR-003, FLR-011): add some, release some (a guest left early, or the party changes seats).
// A chair named in both lists simply stays. A group always keeps at least one chair.
public sealed record ChangeOrderChairsRequest
{
    public IReadOnlyList<int> AddChairIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> RemoveChairIds { get; init; } = Array.Empty<int>();
    public ChairReleaseReason Reason { get; init; } = ChairReleaseReason.Moved;
    public string RowVersion { get; init; } = string.Empty;
}
