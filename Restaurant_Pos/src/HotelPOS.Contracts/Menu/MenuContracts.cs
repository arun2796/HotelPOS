using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Menu;

public static class MenuLimits
{
    public const int NameMaxLength = 100;
    public const int CodeMaxLength = 20;
    public const int DescriptionMaxLength = 500;
    public const int MaxSortOrder = 9999;
    public const decimal MaxPrice = 1_000_000m;
    public const decimal MaxPriceDelta = 100_000m;
    public const int MaxModifierSelections = 20;
    public const int MaxImageBytes = 2 * 1024 * 1024;
    public const int ImageMaxPixels = 512;

    // Portions (Quarter, Half, Full...) of one item.
    public const int MaxPortions = 12;
    public const int PortionNameMaxLength = 40;
    public const decimal PortionQuantityMax = 100_000m;
}

public static class MenuImageRoutes
{
    public const string RequestPath = "/images/menu";

    public static string UrlFor(string fileName) => RequestPath + "/" + fileName;
}

public sealed record CategoryDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public bool IsActive { get; init; }

    public int ItemCount { get; init; }

    // Phase 49: the top-level category this one sits under; null for a top-level category.
    public int? ParentId { get; init; }

    public string? ParentName { get; init; }
}

public sealed record CreateCategoryRequest
{
    public string Name { get; init; } = string.Empty;
    public int SortOrder { get; init; }

    // Phase 49: make this a subcategory of that top-level category.
    public int? ParentId { get; init; }
}

public sealed record UpdateCategoryRequest
{
    public string Name { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public bool IsActive { get; init; } = true;

    public bool DeactivateItems { get; init; }

    // Phase 49: null keeps the current parent (old clients never send it), 0 makes the category top-level, an id makes it a subcategory.
    public int? ParentId { get; init; }
}

public sealed record StationDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public bool IsActive { get; init; }

    // Phase 49: per-station uncollected-food reminder; null = the global setting.
    public int? PickupReminderMinutes { get; init; }
}

public sealed record SaveStationRequest
{
    public string Name { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public bool IsActive { get; init; } = true;

    // Phase 49: null keeps the stored value (old clients), negative clears it (use the setting), 0 = no reminder, above 0 = minutes.
    public int? PickupReminderMinutes { get; init; }
}

public sealed record TaxDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public decimal RatePercent { get; init; }
    public bool IsActive { get; init; }
}

public sealed record SaveTaxRequest
{
    public string Name { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public decimal RatePercent { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed record ModifierGroupDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int MinSelections { get; init; }
    public int MaxSelections { get; init; }
    public bool IsActive { get; init; }
    public IReadOnlyList<ModifierOptionDto> Options { get; init; } = Array.Empty<ModifierOptionDto>();
}

public sealed record ModifierOptionDto
{
    public int Id { get; init; }
    public int ModifierGroupId { get; init; }
    public string Name { get; init; } = string.Empty;
    public decimal PriceDelta { get; init; }
    public int SortOrder { get; init; }
    public bool IsActive { get; init; }
}

public sealed record SaveModifierGroupRequest
{
    public string Name { get; init; } = string.Empty;
    public int MinSelections { get; init; }
    public int MaxSelections { get; init; } = 1;
    public bool IsActive { get; init; } = true;
}

public sealed record SaveModifierOptionRequest
{
    public string Name { get; init; } = string.Empty;
    public decimal PriceDelta { get; init; }
    public int SortOrder { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed record MenuItemDto
{
    public int Id { get; init; }
    public int CategoryId { get; init; }
    public string CategoryName { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Code { get; init; }
    public string? Description { get; init; }
    public decimal Price { get; init; }
    public int? TaxId { get; init; }
    public string? TaxName { get; init; }
    public decimal TaxRatePercent { get; init; }
    public int PreparationStationId { get; init; }
    public string StationName { get; init; } = string.Empty;
    public bool IsAvailable { get; init; }
    // STK-004: switched off by hand, independent of the count. IsAvailable is the effective state.
    public bool ManuallyUnavailable { get; init; }
    public bool IsActive { get; init; }

    public string? ImageUrl { get; init; }

    public string? HsnSac { get; init; }

    // BIL-009: false = no kitchen ticket for this item (counter sale).
    public bool RequiresPreparation { get; init; } = true;

    public decimal PackagingCharge { get; init; }
    public StockTrackingMode StockMode { get; init; }
    public int? StockOpening { get; init; }
    public int? StockRemaining { get; init; }
    public int? ReorderLevel { get; init; }

    public int SortOrder { get; init; }
    public IReadOnlyList<int> ModifierGroupIds { get; init; } = Array.Empty<int>();

    // Every portion, switched-off ones included (the admin edits them). Price is the default portion's price.
    public IReadOnlyList<MenuItemPortionDto> Portions { get; init; } = Array.Empty<MenuItemPortionDto>();

    public string RowVersion { get; init; } = string.Empty;
}

// One way an item is sold ("Half", 500 GM, 180). Quantity and unit are labels; they never change a price.
public sealed record MenuItemPortionDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public decimal? Quantity { get; init; }
    public string? Unit { get; init; }
    public decimal Price { get; init; }
    public bool IsDefault { get; init; }
    public bool IsActive { get; init; } = true;
    public int SortOrder { get; init; }

    // Phase 49 (BD-19): stock counts one sale of this portion takes (1 = a whole count; 0.5 for a half).
    public decimal StockUnitsPerPortion { get; init; } = 1m;
}

// One row of the Portions table of the item form. Id is the portion being kept (null for a new one).
public sealed record SaveMenuItemPortionRequest
{
    public int? Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public decimal? Quantity { get; init; }
    public string? Unit { get; init; }
    public decimal Price { get; init; }
    public bool IsDefault { get; init; }
    public bool IsActive { get; init; } = true;
    public int SortOrder { get; init; }

    // Phase 49 (BD-19): null keeps the stored value.
    public decimal? StockUnitsPerPortion { get; init; }
}

// The kitchen supervisor's stock count. Mode None stops counting; Exact / Approximate restart the count at Quantity
// (Add = true adds Quantity to what is left instead, for a second vessel).
public sealed record SetStockRequest
{
    public StockTrackingMode Mode { get; init; }
    public int? Quantity { get; init; }
    public bool Add { get; init; }
}

public sealed record MenuItemQuery
{
    public int? CategoryId { get; init; }
    public string? Search { get; init; }
    public bool IncludeInactive { get; init; }
}

public sealed record CreateMenuItemRequest
{
    public int CategoryId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Code { get; init; }
    public string? Description { get; init; }
    public decimal Price { get; init; }
    public int? TaxId { get; init; }
    public int PreparationStationId { get; init; }
    public int SortOrder { get; init; }
    public bool IsAvailable { get; init; } = true;
    public IReadOnlyList<int> ModifierGroupIds { get; init; } = Array.Empty<int>();
    public string? HsnSac { get; init; }
    public bool RequiresPreparation { get; init; } = true;
    public decimal PackagingCharge { get; init; }

    // Null makes one "Regular" portion at Price (an older client). Otherwise exactly these portions; Price is then ignored.
    public IReadOnlyList<SaveMenuItemPortionRequest>? Portions { get; init; }
}

public sealed record UpdateMenuItemRequest
{
    public int CategoryId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Code { get; init; }
    public string? Description { get; init; }
    public decimal Price { get; init; }
    public int? TaxId { get; init; }
    public int PreparationStationId { get; init; }
    public int SortOrder { get; init; }
    public bool IsAvailable { get; init; } = true;
    public bool IsActive { get; init; } = true;
    public IReadOnlyList<int> ModifierGroupIds { get; init; } = Array.Empty<int>();
    public string? HsnSac { get; init; }
    // Null keeps the stored value (an older client that does not know the flag).
    public bool? RequiresPreparation { get; init; }
    public decimal PackagingCharge { get; init; }

    // Null leaves the portions as they are; an older client that only changes Price changes the default portion's price.
    // Otherwise the item gets exactly these portions, and Price is ignored.
    public IReadOnlyList<SaveMenuItemPortionRequest>? Portions { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record SetAvailabilityRequest
{
    public bool IsAvailable { get; init; }
}

public sealed record MenuDto
{
    public int Version { get; init; }
    public bool NotModified { get; init; }
    public IReadOnlyList<MenuCategoryDto> Categories { get; init; } = Array.Empty<MenuCategoryDto>();
    public IReadOnlyList<MenuEntryDto> Items { get; init; } = Array.Empty<MenuEntryDto>();
    public IReadOnlyList<MenuModifierGroupDto> ModifierGroups { get; init; } = Array.Empty<MenuModifierGroupDto>();
}

// ToString is what screen readers announce for a category in a list (UI Automation): the name, not the record dump.
public sealed record MenuCategoryDto(int Id, string Name, int SortOrder, int? ParentId = null)
{
    public override string ToString() => Name;
}

public sealed record MenuEntryDto
{
    public int Id { get; init; }
    public int CategoryId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Code { get; init; }
    public decimal Price { get; init; }
    public int? TaxId { get; init; }
    public decimal TaxRatePercent { get; init; }
    public int StationId { get; init; }
    public bool IsAvailable { get; init; }
    public bool ManuallyUnavailable { get; init; }
    public decimal PackagingCharge { get; init; }
    public StockTrackingMode StockMode { get; init; }
    public int? StockRemaining { get; init; }
    public int? ReorderLevel { get; init; }

    // Phase 14 (BD-18): false = no kitchen ticket for this item (the Quick bill counter sale lists only these). Older servers omit it: true.
    public bool RequiresPreparation { get; init; } = true;

    public string? ImageUrl { get; init; }
    public int SortOrder { get; init; }
    public IReadOnlyList<int> ModifierGroupIds { get; init; } = Array.Empty<int>();

    // The portions on sale (switched-off ones left out), default first and then by sort order. Price is the default
    // portion's price. Never empty for an item of this server version.
    public IReadOnlyList<MenuItemPortionDto> Portions { get; init; } = Array.Empty<MenuItemPortionDto>();
}

public sealed record MenuModifierGroupDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int MinSelections { get; init; }
    public int MaxSelections { get; init; }
    public IReadOnlyList<MenuModifierOptionDto> Options { get; init; } = Array.Empty<MenuModifierOptionDto>();
}

public sealed record MenuModifierOptionDto(int Id, string Name, decimal PriceDelta);
