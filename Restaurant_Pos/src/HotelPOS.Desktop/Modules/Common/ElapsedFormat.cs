using System.Globalization;

namespace HotelPOS.Desktop.Modules.Common;

/// <summary>
/// One elapsed-time wording for timers (kitchen tickets, active orders): "12 min", "1 h 05" (or "1 h 05 min"), and from a day on
/// "10 d 6 h", so a ticket left open for days never reads like a broken timer ("246 h 05").
/// </summary>
public static class ElapsedFormat
{
    public static string Minutes(int minutes, bool minuteSuffix = false)
    {
        minutes = Math.Max(0, minutes);
        if (minutes < 60)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{minutes} min");
        }

        if (minutes < 24 * 60)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{minutes / 60} h {minutes % 60:00}{(minuteSuffix ? " min" : string.Empty)}");
        }

        var days = minutes / (24 * 60);
        var hours = minutes % (24 * 60) / 60;
        return string.Create(CultureInfo.CurrentCulture, $"{days} d {hours} h");
    }
}
