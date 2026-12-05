using System.Globalization;

namespace HotelPOS.Client.Services;

/// <summary>
/// Money for staff to read on the waiter / Android screens: the rupee sign and Indian digit grouping, the same text the desktop
/// shows (HotelPOS.Desktop Rupees / Money): "₹220.00", "₹1,150.00", "₹1,23,456.50", "-₹27.00". Display only: an amount box a
/// person types into keeps a plain number, and printed KOTs / bills keep their own formats.
/// </summary>
public static class Rupees
{
    private static readonly CultureInfo India = CultureInfo.GetCultureInfo("en-IN");

    public static string Format(decimal amount) =>
        (amount < 0 ? "-₹" : "₹") + Math.Abs(amount).ToString("#,##0.00", India);
}
