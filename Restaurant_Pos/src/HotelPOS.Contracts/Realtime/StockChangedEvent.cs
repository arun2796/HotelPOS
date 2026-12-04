using HotelPOS.Contracts.Menu;

namespace HotelPOS.Contracts.Realtime;

// Live stock (Phase 11): the new state of every dish whose count or sold-out switch changed in one commit. It carries the menu
// version the change produced. A client that holds the previous version patches its menu in place (MenuStockPatch) and skips
// the full reload that the MenuChanged event of the same version would otherwise cause; any other client just reloads.
public sealed record StockChangedEvent : RealtimeEvent
{
    public int MenuVersion { get; init; }
    public IReadOnlyList<StockLevelDto> Levels { get; init; } = Array.Empty<StockLevelDto>();
}
