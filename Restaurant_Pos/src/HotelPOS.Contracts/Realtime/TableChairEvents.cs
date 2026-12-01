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
