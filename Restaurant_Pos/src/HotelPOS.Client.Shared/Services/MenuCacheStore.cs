using HotelPOS.Contracts.Menu;

namespace HotelPOS.Client.Services;

/// <summary>
/// Phase 16 gap (PERF): keeps the last menu on the device so a restarted app asks the server "has the menu changed since version N?"
/// (a few bytes when it has not) instead of downloading the whole menu again. The menu is never shown from this copy on its own:
/// it only supplies the version for the revalidation request. Keyed by the server address, so a phone moved to another restaurant
/// never reuses the wrong menu.
/// </summary>
public interface IMenuCacheStore
{
    Task<MenuDto?> LoadAsync(string serverKey);

    Task SaveAsync(string serverKey, MenuDto menu);
}

/// <summary>Default for hosts without a place to keep it (the browser, unit tests): every start downloads the menu.</summary>
public sealed class NoMenuCacheStore : IMenuCacheStore
{
    public Task<MenuDto?> LoadAsync(string serverKey) => Task.FromResult<MenuDto?>(null);

    public Task SaveAsync(string serverKey, MenuDto menu) => Task.CompletedTask;
}
