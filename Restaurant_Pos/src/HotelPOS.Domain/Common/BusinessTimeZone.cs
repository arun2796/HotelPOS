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

        return false;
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
