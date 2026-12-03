using HotelPOS.Client.Services;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Android.Services;

/// <summary>
/// Files on the phone for the menu import (Phase 15): the system file picker for the Excel / CSV file to upload, and the share
/// sheet for the template and the menu export (the app has no storage permission; the share sheet lets the user save the file
/// to Drive or send it to another app).
/// </summary>
public sealed class MauiFileHost : IFileHost
{
    // Import files are small; the server refuses more than its own limit with a clear message, this only guards memory.
    private const long MaxBytes = 12L * 1024 * 1024;

    private readonly ILogger<MauiFileHost> _logger;

    public MauiFileHost(ILogger<MauiFileHost> logger)
    {
        _logger = logger;
    }

    public async Task<PickedFile?> PickImportFileAsync(CancellationToken ct = default)
    {
        var types = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            [DevicePlatform.Android] = new[]
            {
                "text/csv",
                "text/comma-separated-values",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "application/vnd.ms-excel",
                "application/octet-stream",
            },
        });

        var picked = await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose the menu file", FileTypes = types }));
        if (picked is null)
        {
            return null;
        }

        await using var stream = await picked.OpenReadAsync();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return buffer.Length > MaxBytes ? null : new PickedFile(picked.FileName, buffer.ToArray());
    }

    public async Task<PickedFile?> PickImageAsync(CancellationToken ct = default)
    {
        // The system document picker needs no storage permission; the server accepts JPEG or PNG only and says so itself.
        var picked = await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose the dish picture", FileTypes = FilePickerFileType.Images }));
        if (picked is null)
        {
            return null;
        }

        await using var stream = await picked.OpenReadAsync();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return buffer.Length > MaxBytes ? null : new PickedFile(picked.FileName, buffer.ToArray());
    }

    public async Task<string?> ShareFileAsync(byte[] content, string fileName, string contentType, CancellationToken ct = default)
    {
        try
        {
            var folder = Path.Combine(FileSystem.CacheDirectory, "exports");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, fileName);
            await File.WriteAllBytesAsync(path, content, ct);
            await MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareFileRequest(fileName, new ShareFile(path, contentType))));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Java.Lang.Exception)
        {
            _logger.LogWarning(ex, "The file {File} could not be shared", fileName);
            return "This device could not share the file.";
        }
    }
}
