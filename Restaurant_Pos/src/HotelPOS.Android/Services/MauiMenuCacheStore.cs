using System.Text.Json;
using HotelPOS.Client.Services;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Menu;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Android.Services;

/// <summary>
/// The last menu as a file in the app's private cache folder (Phase 16 gap): a restart revalidates it by version instead of
/// downloading the whole menu. A corrupt or unreadable file is treated as "no cache"; the OS may clear the folder at any time.
/// </summary>
public sealed class MauiMenuCacheStore : IMenuCacheStore
{
    private readonly ILogger<MauiMenuCacheStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MauiMenuCacheStore(ILogger<MauiMenuCacheStore> logger)
    {
        _logger = logger;
    }

    private static string PathFor(string serverKey) =>
        System.IO.Path.Combine(FileSystem.CacheDirectory, "menu-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(serverKey)))[..16] + ".json");

    public async Task<MenuDto?> LoadAsync(string serverKey)
    {
        await _gate.WaitAsync();
        try
        {
            var path = PathFor(serverKey);
            if (!File.Exists(path))
            {
                return null;
            }

            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<MenuDto>(stream, PosJson.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogInformation(ex, "The stored menu could not be read; the menu is downloaded again");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(string serverKey, MenuDto menu)
    {
        await _gate.WaitAsync();
        try
        {
            var path = PathFor(serverKey);
            var temp = path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, menu, PosJson.Options);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogInformation(ex, "The menu could not be stored on the device");
        }
        finally
        {
            _gate.Release();
        }
    }
}
