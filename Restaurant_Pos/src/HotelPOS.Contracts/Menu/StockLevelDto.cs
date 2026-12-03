using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Menu;

// The stock state of one dish as every screen needs it. IsAvailable is the effective state (not switched off by hand and not run out).
public sealed record StockLevelDto
{
    public int MenuItemId { get; init; }
    public StockTrackingMode StockMode { get; init; }
    public int? StockRemaining { get; init; }
    public bool IsAvailable { get; init; }
    public bool ManuallyUnavailable { get; init; }
}

// Applies a StockChanged event to a loaded menu without a reload. Returns null when the menu is not exactly one version behind
// the event (a change was missed or the menu is newer): the caller then reloads the menu as before.
public static class MenuStockPatch
{
    public static MenuDto? Apply(MenuDto? menu, int eventMenuVersion, IReadOnlyList<StockLevelDto> levels)
    {
        if (menu is null || menu.Version != eventMenuVersion - 1)
        {
            return null;
        }

        var byId = levels.ToDictionary(l => l.MenuItemId);
        var items = menu.Items.Select(i => byId.TryGetValue(i.Id, out var level)
            ? i with { StockMode = level.StockMode, StockRemaining = level.StockRemaining, IsAvailable = level.IsAvailable, ManuallyUnavailable = level.ManuallyUnavailable }
            : i).ToList();
        return menu with { Version = eventMenuVersion, Items = items };
    }
}
