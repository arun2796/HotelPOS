using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Menu;

namespace HotelPOS.Client.Services;

/// <summary>
/// Phase 15 (Phase 11 gap): the menu admin and the menu import on the phone / tablet. Same routes, policies and DTOs as the
/// desktop's menu screens (<c>menu.manage</c>, <c>import.run</c>); nothing here is new on the server.
/// </summary>
public sealed class MenuAdminApi
{
    private readonly WebApiClient _api;

    public MenuAdminApi(WebApiClient api)
    {
        _api = api;
    }

    public Task<ApiResult<List<CategoryDto>>> GetCategoriesAsync(CancellationToken ct = default) =>
        _api.GetAsync<List<CategoryDto>>("api/categories", ct);

    /// <summary>Every dish, switched-off ones included when asked (the admin list shows them greyed).</summary>
    public Task<ApiResult<List<MenuItemDto>>> GetItemsAsync(bool includeInactive, CancellationToken ct = default) =>
        _api.GetAsync<List<MenuItemDto>>("api/menu-items?includeInactive=" + (includeInactive ? "true" : "false"), ct);

    public Task<ApiResult<MenuItemDto>> GetItemAsync(int id, CancellationToken ct = default) =>
        _api.GetAsync<MenuItemDto>($"api/menu-items/{id}", ct);

    public Task<ApiResult<MenuItemDto>> UpdateItemAsync(int id, UpdateMenuItemRequest request, CancellationToken ct = default) =>
        _api.PutAsync<MenuItemDto>($"api/menu-items/{id}", request, null, ct);

    public Task<ApiResult<MenuItemDto>> CreateItemAsync(CreateMenuItemRequest request, CancellationToken ct = default) =>
        _api.PostAsync<MenuItemDto>("api/menu-items", request, null, ct);

    /// <summary>"Delete" in the app is the server's deactivation: the dish leaves the menu and keeps its sales history (DELETE api/menu-items/{id}).</summary>
    public Task<ApiResult<MenuItemDto>> DeactivateItemAsync(int id, CancellationToken ct = default) =>
        _api.DeleteAsync<MenuItemDto>($"api/menu-items/{id}", ct);

    public Task<ApiResult<List<TaxDto>>> GetTaxesAsync(CancellationToken ct = default) =>
        _api.GetAsync<List<TaxDto>>("api/taxes", ct);

    public Task<ApiResult<List<StationDto>>> GetStationsAsync(CancellationToken ct = default) =>
        _api.GetAsync<List<StationDto>>("api/stations", ct);

    public Task<ApiResult<List<ModifierGroupDto>>> GetModifierGroupsAsync(CancellationToken ct = default) =>
        _api.GetAsync<List<ModifierGroupDto>>("api/modifier-groups", ct);

    /// <summary>POST api/menu-items/{id}/image (multipart field "file"; JPEG or PNG, the server checks type and size).</summary>
    public Task<ApiResult<MenuItemDto>> UploadImageAsync(int id, PickedFile file, CancellationToken ct = default) =>
        _api.UploadAsync<MenuItemDto>($"api/menu-items/{id}/image", file.Content, file.Name,
            file.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg", new Dictionary<string, string>(), ct);

    public Task<ApiResult<MenuItemDto>> RemoveImageAsync(int id, CancellationToken ct = default) =>
        _api.DeleteAsync<MenuItemDto>($"api/menu-items/{id}/image", ct);

    /// <summary>Everything the full edit form can change; null portions keep what the server has.</summary>
    public static UpdateMenuItemRequest ToUpdate(MenuItemDto item, MenuItemForm form) => new()
    {
        CategoryId = form.CategoryId,
        Name = form.Name,
        Code = string.IsNullOrWhiteSpace(form.Code) ? null : form.Code.Trim(),
        Description = string.IsNullOrWhiteSpace(form.Description) ? null : form.Description.Trim(),
        Price = form.Price,
        TaxId = form.TaxId,
        PreparationStationId = form.StationId,
        SortOrder = item.SortOrder,
        IsAvailable = item.IsAvailable,
        IsActive = form.IsActive,
        ModifierGroupIds = form.ModifierGroupIds,
        HsnSac = item.HsnSac,
        RequiresPreparation = form.RequiresPreparation,
        PackagingCharge = form.PackagingCharge,
        Portions = form.Portions,
        RowVersion = item.RowVersion,
    };

    public static CreateMenuItemRequest ToCreate(MenuItemForm form) => new()
    {
        CategoryId = form.CategoryId,
        Name = form.Name,
        Code = string.IsNullOrWhiteSpace(form.Code) ? null : form.Code.Trim(),
        Description = string.IsNullOrWhiteSpace(form.Description) ? null : form.Description.Trim(),
        Price = form.Price,
        TaxId = form.TaxId,
        PreparationStationId = form.StationId,
        IsAvailable = true,
        ModifierGroupIds = form.ModifierGroupIds,
        RequiresPreparation = form.RequiresPreparation,
        PackagingCharge = form.PackagingCharge,
        Portions = form.Portions,
    };

    /// <summary>The edit form changes name, category, price, active and the sold-out flag; everything else is sent back as the server has it.</summary>
    public static UpdateMenuItemRequest ToUpdate(MenuItemDto item, string name, int categoryId, decimal price, bool isActive, bool isAvailable) => new()
    {
        CategoryId = categoryId,
        Name = name,
        Code = item.Code,
        Description = item.Description,
        Price = price,
        TaxId = item.TaxId,
        PreparationStationId = item.PreparationStationId,
        SortOrder = item.SortOrder,
        IsAvailable = isAvailable,
        IsActive = isActive,
        ModifierGroupIds = item.ModifierGroupIds,
        HsnSac = item.HsnSac,
        RequiresPreparation = item.RequiresPreparation,
        PackagingCharge = item.PackagingCharge,
        // Portions stay as they are: with several portions the default portion's price is changed through Price (older-client rule).
        Portions = null,
        RowVersion = item.RowVersion,
    };

    // ---- Import (api/import/*) ----
    public Task<ApiResult<ImportPreviewDto>> PreviewImportAsync(PickedFile file, CancellationToken ct = default) =>
        _api.UploadAsync<ImportPreviewDto>("api/import/preview", file.Content, file.Name, ContentTypeOf(file.Name), Fields(false, false), ct);

    public Task<ApiResult<ImportResultDto>> ApplyImportAsync(PickedFile file, bool skipInvalid, bool resetStock, CancellationToken ct = default) =>
        _api.UploadAsync<ImportResultDto>("api/import/apply", file.Content, file.Name, ContentTypeOf(file.Name), Fields(skipInvalid, resetStock), ct);

    public Task<ApiResult<ImportBatchDto>> UndoImportAsync(CancellationToken ct = default) =>
        _api.PostAsync<ImportBatchDto>("api/import/undo", null, null, ct);

    public Task<ApiResult<ImportBatchDto>> GetLastImportAsync(CancellationToken ct = default) =>
        _api.GetAsync<ImportBatchDto>("api/import/last", ct);

    public Task<ApiResult<byte[]>> DownloadTemplateAsync(CancellationToken ct = default) =>
        _api.DownloadAsync("api/import/template?kind=" + ImportKind.Menu, ct);

    public Task<ApiResult<byte[]>> DownloadMenuExportAsync(bool includeStock, CancellationToken ct = default) =>
        _api.DownloadAsync("api/import/menu-export?includeStock=" + (includeStock ? "true" : "false"), ct);

    private static string ContentTypeOf(string fileName) =>
        fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? "text/csv" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    // The same form fields as the desktop wizard; the server guesses the column mapping from the header names.
    private static Dictionary<string, string> Fields(bool skipInvalid, bool resetStock) => new()
    {
        ["kind"] = ImportKind.Menu.ToString(),
        ["skipInvalid"] = skipInvalid ? "true" : "false",
        ["resetStock"] = resetStock ? "true" : "false",
    };
}

/// <summary>A file the user picked on the device (the import file).</summary>
public sealed record PickedFile(string Name, byte[] Content);

/// <summary>
/// What the host (the Android app) does with files: choose one to upload, and hand a downloaded file to the user (share sheet /
/// save). A host without it answers with a message and the screens say so.
/// </summary>
public interface IFileHost
{
    /// <summary>Opens the system file picker for .xlsx / .csv; null when the user cancelled.</summary>
    Task<PickedFile?> PickImportFileAsync(CancellationToken ct = default);

    /// <summary>Opens the system picker for a JPEG / PNG dish picture; null when cancelled or when the host cannot.</summary>
    Task<PickedFile?> PickImageAsync(CancellationToken ct = default) => Task.FromResult<PickedFile?>(null);

    /// <summary>Gives <paramref name="content"/> to the user; returns null when handed over, otherwise the message for the toast.</summary>
    Task<string?> ShareFileAsync(byte[] content, string fileName, string contentType, CancellationToken ct = default);
}

/// <summary>Default when the host has no file support.</summary>
public sealed class NoFileHost : IFileHost
{
    public Task<PickedFile?> PickImportFileAsync(CancellationToken ct = default) => Task.FromResult<PickedFile?>(null);

    public Task<string?> ShareFileAsync(byte[] content, string fileName, string contentType, CancellationToken ct = default) =>
        Task.FromResult<string?>("This device cannot save files from the app.");
}

/// <summary>The values of the dish form (create and edit); built by the page, turned into a request by <see cref="MenuAdminApi"/>.</summary>
public sealed record MenuItemForm
{
    public string Name { get; init; } = string.Empty;
    public int CategoryId { get; init; }
    public string? Code { get; init; }
    public string? Description { get; init; }
    public decimal Price { get; init; }
    public int? TaxId { get; init; }
    public int StationId { get; init; }
    public bool IsActive { get; init; } = true;
    public bool RequiresPreparation { get; init; } = true;
    public decimal PackagingCharge { get; init; }
    public IReadOnlyList<int> ModifierGroupIds { get; init; } = Array.Empty<int>();

    /// <summary>Null keeps the stored portions (edit) or makes one "Regular" portion at <see cref="Price"/> (create).</summary>
    public IReadOnlyList<SaveMenuItemPortionRequest>? Portions { get; init; }
}
