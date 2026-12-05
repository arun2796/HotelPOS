using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Floor;

/// <summary>HPOS-F001: Active tables owned by or assigned to the signed-in waiter, with synchronized KPI counters.</summary>
public sealed record WaiterTablesOverviewDto
{
    public IReadOnlyList<MyTableDto> Tables { get; init; } = Array.Empty<MyTableDto>();
    public int TableCount { get; init; }
    public int TotalGuestCount { get; init; }
    public int ActiveOrderCount { get; init; }
    public int ReadyItemCount { get; init; }
    public int BillRequestedCount { get; init; }
    public decimal TotalOrderAmount { get; init; }
    public DateTime ServerTimeUtc { get; init; }
}

public sealed record MyTableDto
{
    public int TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public string? TableName { get; init; }
    public string SectionName { get; init; } = string.Empty;
    public IReadOnlyList<string> MergedTableCodes { get; init; } = Array.Empty<string>();
    public TableStatus TableStatus { get; init; }
    public int GuestCount { get; init; }
    public int ActiveOrderCount { get; init; }
    public int PrimaryOrderId { get; init; }
    public int PrimaryOrderNumber { get; init; }
    public OrderStatus PrimaryOrderStatus { get; init; }
    public int ReadyItemCount { get; init; }
    public int ReadyTicketCount { get; init; }
    public string BillRequestStatus { get; init; } = "None";
    public bool HasBillRequested { get; init; }
    public DateTime LastActivityUtc { get; init; }
    public decimal? OrderAmount { get; init; }
    public bool HasOtherWaiterOrders { get; init; }
    public int OtherWaiterOrderCount { get; init; }

    public string DisplayTableLabel => MergedTableCodes.Count == 0
        ? TableCode
        : $"{TableCode} + {string.Join(", ", MergedTableCodes)}";
}

/// <summary>HPOS-F003: Server-projected live table order overview across selected, filtered, or all tables.</summary>
public sealed record TableOrderOverviewDto
{
    public TableOverviewSummaryDto Summary { get; init; } = new();
    public IReadOnlyList<TableOverviewRowDto> Tables { get; init; } = Array.Empty<TableOverviewRowDto>();
    public DateTime ServerTimeUtc { get; init; }
}

/// <summary>Server-calculated financial and operational totals for the selected set of tables.</summary>
public sealed record TableOverviewSummaryDto
{
    public int SelectedTableCount { get; init; }
    public int ActiveTableCount { get; init; }
    public int GuestCount { get; init; }
    public int ActiveOrderCount { get; init; }
    public decimal FoodValue { get; init; }
    public decimal ParcelCharges { get; init; }
    public decimal Discounts { get; init; }
    public decimal GstAmount { get; init; }
    public decimal RoundOffAmount { get; init; }
    public decimal BilledTotalValue { get; init; }
    public decimal EstimatedUnbilledValue { get; init; }
    public decimal TotalOrderValue { get; init; }
    public decimal PaidAmount { get; init; }
    public decimal OutstandingAmount { get; init; }
}

public sealed record TableOverviewRowDto
{
    public int TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public string? TableName { get; init; }
    public int SectionId { get; init; }
    public string SectionName { get; init; } = string.Empty;
    public int Capacity { get; init; }
    public TableStatus TableStatus { get; init; }
    public int GuestCount { get; init; }
    public int? MergedIntoTableId { get; init; }
    public string? MergedIntoTableCode { get; init; }
    public IReadOnlyList<string> MergedTableCodes { get; init; } = Array.Empty<string>();
    public bool IsMergedCompanion => MergedIntoTableId is not null;
    public DateTime? OccupiedAtUtc { get; init; }
    public int ActiveOrderCount { get; init; }
    public int? PrimaryOrderNumber { get; init; }
    public string AssignedWaiterSummary { get; init; } = string.Empty;
    public decimal FoodValue { get; init; }
    public decimal ParcelCharges { get; init; }
    public decimal Discounts { get; init; }
    public decimal GstAmount { get; init; }
    public decimal RoundOffAmount { get; init; }
    public decimal BilledTotalValue { get; init; }
    public decimal EstimatedUnbilledValue { get; init; }
    public decimal TotalOrderValue { get; init; }
    public decimal PaidAmount { get; init; }
    public decimal OutstandingAmount { get; init; }
    public string BillStatusSummary { get; init; } = "No bill";
    public string PaymentStatusSummary { get; init; } = "Unpaid";
    public string KitchenStatusSummary { get; init; } = "—";
    public IReadOnlyList<TableOverviewOrderDto> Orders { get; init; } = Array.Empty<TableOverviewOrderDto>();
}

public sealed record TableOverviewOrderDto
{
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public int TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public int WaiterId { get; init; }
    public string WaiterName { get; init; } = string.Empty;
    public int GuestCount { get; init; }
    public OrderStatus Status { get; init; }
    public string KitchenStatusSummary { get; init; } = "—";
    public DateTime OpenedAtUtc { get; init; }
    public bool HasFinalizedOrOpenBills { get; init; }
    public string BillStatus { get; init; } = "Unbilled";
    public string PaymentStatus { get; init; } = "Unpaid";
    public decimal FoodValue { get; init; }
    public decimal ParcelCharges { get; init; }
    public decimal Discounts { get; init; }
    public decimal GstAmount { get; init; }
    public decimal BilledTotalValue { get; init; }
    public decimal EstimatedUnbilledValue { get; init; }
    public decimal RoundOffAmount { get; init; }
    public decimal TotalOrderValue { get; init; }
    public decimal PaidAmount { get; init; }
    public decimal OutstandingAmount { get; init; }
    public IReadOnlyList<Orders.SeatGroupStatusDto> SeatGroups { get; init; } = Array.Empty<Orders.SeatGroupStatusDto>();
    public IReadOnlyList<TableOverviewItemDto> Items { get; init; } = Array.Empty<TableOverviewItemDto>();
}

public sealed record TableOverviewItemDto
{
    public int OrderItemId { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string? PortionName { get; init; }
    public string? SeatCode { get; init; }
    public int Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal PackagingCharge { get; init; }

    // True: PackagingCharge is charged once on the line and UnitPrice is the food price alone. False (older lines): UnitPrice already holds the packaging per unit.
    public bool PackagingPerLine { get; init; }
    public bool IsParcel { get; init; }
    public decimal LineTotal { get; init; }
    public OrderItemStatus Status { get; init; }
    public KitchenOrderStatus? KitchenStatus { get; init; }
    public string? Modifiers { get; init; }
}
