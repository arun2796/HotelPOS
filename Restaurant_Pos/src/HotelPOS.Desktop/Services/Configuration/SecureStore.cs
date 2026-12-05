using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Desktop.Services.Configuration;

public interface ISecureStore
{
    void Save(string name, string value);

    string? Load(string name);

    void Delete(string name);
}

public sealed class DpapiSecureStore : ISecureStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HotelPOS.Desktop.v1");

    private readonly AppPaths _paths;
    private readonly ILogger<DpapiSecureStore> _logger;

    public DpapiSecureStore(AppPaths paths, ILogger<DpapiSecureStore> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    public void Save(string name, string value)
    {
        _cache.TryRemove(name, out _);
        try
        {
            var path = PathFor(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path, protectedBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            _logger.LogWarning(ex, "Could not persist secure item {Name}", name);
        }
    }

    // PERF: the device secret is read for every API call (AuthDelegatingHandler), often on the UI thread. The decrypted value is kept
    // while the file's size and write time are unchanged, so a call costs one file stat instead of a read plus a DPAPI decrypt; a write
    // by this or another process (re-enrolment) changes the stamp and is read again.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime WrittenUtc, long Length, string Value)> _cache = new();

    public string? Load(string name)
    {
        var path = PathFor(name);
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            _cache.TryRemove(name, out _);
            return null;
        }

        if (_cache.TryGetValue(name, out var cached) && cached.WrittenUtc == file.LastWriteTimeUtc && cached.Length == file.Length)
        {
            return cached.Value;
        }

        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            var value = Encoding.UTF8.GetString(bytes);
            _cache[name] = (file.LastWriteTimeUtc, file.Length, value);
            return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            _logger.LogWarning(ex, "Could not read secure item {Name}; discarding it", name);
            Delete(name);
            return null;
        }
    }

    public void Delete(string name)
    {
        _cache.TryRemove(name, out _);
        try
        {
            File.Delete(PathFor(name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete secure item {Name}", name);
        }
    }

    private string PathFor(string name) => Path.Combine(_paths.UserDataDirectory, name + ".dat");
}
