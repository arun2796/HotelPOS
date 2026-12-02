namespace HotelPOS.Contracts.Menu;

// One dish that could not be reserved when an order was sent to the kitchen (STK-009). A refusal lists every short dish at
// once, as the Data of the BUSINESS_RULE error, so the captain fixes the cart in one go. Available is what is left now;
// 0 means "run out" (or switched off by hand, see ManuallyUnavailable).
public sealed record StockShortageDto
{
    public int MenuItemId { get; init; }
    public string Name { get; init; } = string.Empty;
    public int Requested { get; init; }
    public int Available { get; init; }
    public bool ManuallyUnavailable { get; init; }
}
