using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Realtime;

public sealed record ChairStatusChangedEvent : RealtimeEvent
{
    public int TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public string? BillLetter { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public int ChairId { get; init; }
    public int ChairNumber { get; init; }
    public ChairStatus Status { get; init; }
    public int? OrderId { get; init; }
    public int? OrderNumber { get; init; }
    public string? WaiterName { get; init; }
    public int? ReservationId { get; init; }
}

public sealed record TableJoinedEvent : RealtimeEvent
{
    public int PrimaryTableId { get; init; }
    public string PrimaryTableCode { get; init; } = string.Empty;
    public int? ParentOrderId { get; init; }
    public IReadOnlyList<int> TableIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> TableCodes { get; init; } = Array.Empty<string>();
    public bool Joined { get; init; }
}

// Joined tables changed (Phase 5): a group formed, grew, lost a table or ended. Active=false means the party left and every table is
// its own again. Replaces TableJoined (still raised for one release). Like TableStatusChanged it names no order: PrimaryOrderId stays
// null for the public audience (FLR-025); clients read the table to learn the shared order.
public sealed record TableGroupChangedEvent : RealtimeEvent
{
    public int GroupId { get; init; }
    public int PrimaryTableId { get; init; }
    public string PrimaryTableCode { get; init; } = string.Empty;
    public IReadOnlyList<int> TableIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> TableCodes { get; init; } = Array.Empty<string>();
    public int? PrimaryOrderId { get; init; }
    public bool Active { get; init; }
}

// A paid group left its table (Phase 4): only its own chairs were freed. For the staff floor screens; the kitchen does not need it.
public sealed record GroupDepartedEvent : RealtimeEvent
{
    public int OrderId { get; init; }
    public int TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public IReadOnlyList<int> ChairIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
}
