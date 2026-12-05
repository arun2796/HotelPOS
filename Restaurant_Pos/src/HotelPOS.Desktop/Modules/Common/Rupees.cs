using System.Globalization;

namespace HotelPOS.Desktop.Modules.Common;

/// <summary>
/// Money for people to read on screen (KPI cards, grid totals, report totals): the rupee sign and Indian digit grouping,
/// "₹48,230.00", "₹1,23,456.50", "-₹250.00". Display only; stored values, exports and printed receipts keep their own formats.
/// </summary>
public static class Rupees
{
    private static readonly CultureInfo India = CultureInfo.GetCultureInfo("en-IN");

    public static string Format(decimal amount) =>
        (amount < 0 ? "-₹" : "₹") + Math.Abs(amount).ToString("#,##0.00", India);

    /// <summary>Short form for chart centres and axis labels: "₹48.2K", "₹1.4L".</summary>
    public static string Compact(decimal amount) =>
        (amount < 0 ? "-₹" : "₹") + Billing.Money.Compact(Math.Abs(amount));
}
