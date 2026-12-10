using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Orders;

// Name, price, tax rate, station and modifier prices are copied from the menu when the item is added,
// so later menu changes never alter an order or its bill.
public sealed class OrderItem : BaseEntity
{
    private readonly List<OrderItemModifier> _modifiers = new();

    private OrderItem()
    {
    }

    public OrderItem(
        int menuItemId,
        string itemName,
        decimal unitPrice,
        int quantity,
        string? notes,
        int? taxId,
        decimal taxRatePercent,
        int preparationStationId,
        IEnumerable<OrderItemModifier> modifiers,
        bool isParcel = false,
        decimal packagingCharge = 0m,
        string? seatCode = null,
        int? chairId = null,
        bool packagingPerLine = false)
    {
        if (quantity is < 1 or > OrderLimits.MaxQuantity)
        {
            throw new DomainException($"Quantity must be between 1 and {OrderLimits.MaxQuantity}.");
        }

        MenuItemId = menuItemId;
        ItemName = itemName;
        UnitPrice = unitPrice;
        Quantity = quantity;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        TaxId = taxId;
        TaxRatePercent = taxRatePercent;
        PreparationStationId = preparationStationId;
        _modifiers.AddRange(modifiers);
        Status = OrderItemStatus.Draft;
        IsParcel = isParcel;
        PackagingCharge = packagingCharge;
        PackagingPerLine = packagingPerLine;
        SeatCode = string.IsNullOrWhiteSpace(seatCode) ? null : seatCode.Trim().ToUpperInvariant();
        ChairId = chairId;
    }

    // A parcel's packaging charge. Two shapes, told apart by PackagingPerLine:
    //  - PackagingPerLine (every parcel line since Phase 50): UnitPrice is the food price alone and the packaging is charged
    //    ONCE on the line, whatever the quantity (Idli x4 parcel = 4 x 40 + 5).
    //  - older lines: the packaging was folded into UnitPrice, so it was charged per unit. They keep that meaning so past
    //    orders, bills and reports never change.
    public bool IsParcel { get; private set; }
    public decimal PackagingCharge { get; private set; }
    public bool PackagingPerLine { get; private set; }

    // What the line adds on top of (UnitPrice + options) x Quantity: zero for older lines, whose packaging is inside UnitPrice.
    public decimal LinePackaging => PackagingPerLine ? PackagingCharge : 0m;

    // All the packaging the line pays, for the "parcel charges" figure on the screens.
    public decimal ParcelChargeTotal => PackagingPerLine ? PackagingCharge : PackagingCharge * Quantity;

    // "4A": the table code plus the seat letter the dish is for. Null means the whole table.
    public string? SeatCode { get; private set; }

    // HPOS-F007: optional specific ChairId for per-chair item tracking & splitting.
    public int? ChairId { get; private set; }

    // MT5: the table of a joined group the dish is served at (T01: Dosa x4 / T02: Idli x6); null = whole party. The code is copied so the
    // KOT and the kitchen board read it without a join, and keep it if the table is later renamed.
    // A made-up line left by the old equal split of an order ("Equal Share 1/3 (Order #1001)"): it carries a real dish id but was never cooked, so it takes
    // no stock, gives none back and is not an item in the item reports (BD-28, STK-011).
    public bool IsShareLine { get; private set; }

    public int? ServingTableId { get; private set; }
    public string? ServingTableCode { get; private set; }

    public void SetServingTable(int? tableId, string? tableCode)
    {
        ServingTableId = tableId;
        ServingTableCode = tableId is null || string.IsNullOrWhiteSpace(tableCode) ? null : tableCode.Trim().ToUpperInvariant();
    }

    public void SetChair(int? chairId) => ChairId = chairId;

    // Client UAT 2026-12-10 (serving chairs): the chairs the dish is served to — one chair, several chairs, or none for the whole party.
    // Ids are physical chairs (T01-C1 and T02-C1 are two different chairs). The quantity is never multiplied by the chair count: two Dosas
    // for chairs 1 and 3 is one line of quantity two. A single chair is also kept in ChairId (per-chair split and older readers); a dish
    // shared by several chairs leaves ChairId empty. The label ("T01-C1, T01-C3") is frozen when the dish is ordered, so a KOT reprint
    // still names the chairs the kitchen was first told.
    public string? ServingChairIdsCsv { get; private set; }
    public string? ServingChairsLabel { get; private set; }

    public const int MaxServingChairs = 24;
    public const int ServingChairIdsMaxLength = 200;
    public const int ServingChairsLabelMaxLength = 160;

    public IReadOnlyList<int> ServingChairIds =>
        !string.IsNullOrWhiteSpace(ServingChairIdsCsv)
            ? ServingChairIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0)
                .Where(n => n > 0).Distinct().ToArray()
            : ChairId is { } one ? new[] { one } : Array.Empty<int>();

    public void SetServingChairs(IEnumerable<int> chairIds)
    {
        var ids = chairIds.Where(id => id > 0).Distinct().OrderBy(id => id).ToList();
        if (ids.Count > MaxServingChairs)
        {
            throw new DomainException($"A dish can be served to at most {MaxServingChairs} chairs.");
        }

        ServingChairIdsCsv = ids.Count == 0 ? null : string.Join(",", ids.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        ChairId = ids.Count == 1 ? ids[0] : null;
        if (ids.Count == 0)
        {
            ServingChairsLabel = null;
        }
    }

    public void SetServingChairsLabel(string? label)
    {
        var text = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        ServingChairsLabel = text is { Length: > ServingChairsLabelMaxLength } ? text[..(ServingChairsLabelMaxLength - 3)] + "..." : text;
    }

    internal void MoveToOrder(int targetOrderId) => OrderId = targetOrderId;

    // The portion the guest ordered ("Half"), frozen with the line. Null for an item that has a single price (the line is
    // then exactly what it was before portions existed). PortionId is cleared if the admin deletes the portion; the
    // name, quantity and unit stay.
    public int? PortionId { get; private set; }
    public string? PortionName { get; private set; }
    public decimal? PortionQuantity { get; private set; }
    public string? PortionUnit { get; private set; }

    public void SetPortion(int portionId, string name, decimal? quantity, string? unit)
    {
        PortionId = portionId;
        PortionName = name;
        PortionQuantity = quantity;
        PortionUnit = unit;
    }

    // "Chicken Biryani (Half)", "Chicken Biryani (Half) (Parcel)": what the kitchen, the bill and the reports read.
    public string DisplayName => HotelPOS.Contracts.Menu.ItemDisplayName.Compose(ItemName, PortionName);

    public int OrderId { get; private set; }
    public int BatchNumber { get; private set; }
    public int MenuItemId { get; private set; }
    public string ItemName { get; private set; } = string.Empty;
    public decimal UnitPrice { get; private set; }
    public int Quantity { get; private set; }
    public string? Notes { get; private set; }
    public int? TaxId { get; private set; }
    public decimal TaxRatePercent { get; private set; }
    public int PreparationStationId { get; private set; }
    public OrderItemStatus Status { get; private set; }
    public int? CancelledBy { get; private set; }
    public string? CancelReason { get; private set; }

    public IReadOnlyCollection<OrderItemModifier> Modifiers => _modifiers;

    public decimal LineTotal => ((UnitPrice + _modifiers.Sum(m => m.PriceDelta)) * Quantity) + LinePackaging;

    internal void AssignToBatch(int batchNumber, OrderItemStatus status)
    {
        BatchNumber = batchNumber;
        Status = status;
    }

    internal void MarkSent() => Status = OrderItemStatus.Sent;

    public void CancelSent(int userId, string? reason)
    {
        if (Status != OrderItemStatus.Sent)
        {
            throw new DomainException($"{ItemName} is not with the kitchen and cannot be cancelled here.", Contracts.Common.ErrorCodes.InvalidStateTransition);
        }

        Cancel(userId, reason);
    }

    // ORD-007: corrections to a line already with the kitchen. The caller (AmendOrderItemCommand) records the amendment.
    public void ReduceQuantity(int newQuantity)
    {
        if (Status != OrderItemStatus.Sent)
        {
            throw new DomainException($"{ItemName} is not with the kitchen and cannot be amended here.", Contracts.Common.ErrorCodes.InvalidStateTransition);
        }

        if (newQuantity < 1 || newQuantity >= Quantity)
        {
            throw new DomainException("The new quantity must be at least 1 and less than the ordered quantity.");
        }

        Quantity = newQuantity;
    }

    public void ChangeNotes(string? notes)
    {
        if (Status != OrderItemStatus.Sent)
        {
            throw new DomainException($"{ItemName} is not with the kitchen and cannot be amended here.", Contracts.Common.ErrorCodes.InvalidStateTransition);
        }

        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    // Removes options the guest no longer wants (the price of those options comes off the line). Returns the names removed.
    public IReadOnlyList<string> RemoveModifiers(IReadOnlyCollection<int> modifierIds)
    {
        if (Status != OrderItemStatus.Sent)
        {
            throw new DomainException($"{ItemName} is not with the kitchen and cannot be amended here.", Contracts.Common.ErrorCodes.InvalidStateTransition);
        }

        var removed = _modifiers.Where(m => modifierIds.Contains(m.Id)).ToList();
        foreach (var modifier in removed)
        {
            _modifiers.Remove(modifier);
        }

        return removed.Select(m => m.Name).ToList();
    }

    internal void Cancel(int userId, string? reason)
    {
        if (Status == OrderItemStatus.Cancelled)
        {
            return;
        }

        Status = OrderItemStatus.Cancelled;
        CancelledBy = userId;
        CancelReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
    }
}

public sealed class OrderItemModifier
{
    private OrderItemModifier()
    {
    }

    public OrderItemModifier(int modifierOptionId, string name, decimal priceDelta)
    {
        ModifierOptionId = modifierOptionId;
        Name = name;
        PriceDelta = priceDelta;
    }

    public int Id { get; private set; }
    public int OrderItemId { get; private set; }
    public int ModifierOptionId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public decimal PriceDelta { get; private set; }
}
