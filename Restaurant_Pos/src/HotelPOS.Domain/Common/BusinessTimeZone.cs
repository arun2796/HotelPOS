namespace HotelPOS.Domain.Common;

// The venue's time zone (BD-24): business days, invoice periods and printed dates follow it, not the server's zone.
// Accepts an IANA id (Asia/Kolkata) or a Windows id (India Standard Time); an empty or unknown value falls back to the
// server's own zone, which is what every earlier release used.
public static class BusinessTimeZone
{
    public const string DefaultId = "Asia/Kolkata";

    public static bool TryFind(string? id, out TimeZoneInfo zone)
    {
        zone = TimeZoneInfo.Local;
        var text = id?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var candidate in Candidates(text))
        {
            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(candidate);
                return true;
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
            }
        }

        // ICU maps a Windows id to its CANONICAL IANA name, which can be a legacy link (India Standard Time -> Asia/Calcutta).
        // Current Linux distributions (Ubuntu 24.04+, Debian 13) ship those links only in the optional tzdata-legacy package, so the
        // name is missing there although the zone itself (Asia/Kolkata) is installed. Last resort: the installed zone whose own id
        // maps back to the same Windows id.
        if (FindInstalledZoneForWindowsId(text) is { } installed)
        {
            zone = installed;
            return true;
        }

        return false;
    }

    private static TimeZoneInfo? FindInstalledZoneForWindowsId(string id)
    {
        var windowsId = TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var fromIana) && fromIana is not null ? fromIana : id;
        foreach (var installed in TimeZoneInfo.GetSystemTimeZones())
        {
            if (string.Equals(installed.Id, windowsId, StringComparison.OrdinalIgnoreCase)
                || (TimeZoneInfo.TryConvertIanaIdToWindowsId(installed.Id, out var mapped)
                    && string.Equals(mapped, windowsId, StringComparison.OrdinalIgnoreCase)))
            {
                return installed;
            }
        }

        return null;
    }

    public static TimeZoneInfo Resolve(string? id) => TryFind(id, out var zone) ? zone : TimeZoneInfo.Local;

    private static IEnumerable<string> Candidates(string id)
    {
        yield return id;
        if (TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windows) && windows is not null)
        {
            yield return windows;
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) && iana is not null)
        {
            yield return iana;
        }
    }
}
