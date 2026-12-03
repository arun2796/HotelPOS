using System.Globalization;
using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Billing;

public static class InvoiceNumberFormatter
{
    public const int MaxPrefixLength = 20;

    // The counter restarts per period. The number always carries year and month, so it stays unique whatever the policy.
    // yearlyPeriod "FinancialYear" (BD-11, BIL-008) makes Yearly restart in April and key the counter FY2026 for April 2026 to March 2027.
    public static string PeriodKey(string? resetPolicy, DateTime localDate, string? yearlyPeriod = null) => resetPolicy?.Trim().ToUpperInvariant() switch
    {
        "MONTHLY" => localDate.ToString("yyyyMM", CultureInfo.InvariantCulture),
        "NEVER" => "ALL",
        _ when string.Equals(yearlyPeriod?.Trim(), "FinancialYear", StringComparison.OrdinalIgnoreCase) =>
            "FY" + (localDate.Month >= 4 ? localDate.Year : localDate.Year - 1).ToString(CultureInfo.InvariantCulture),
        _ => localDate.ToString("yyyy", CultureInfo.InvariantCulture),
    };

    public static string Format(string? prefix, DateTime localDate, long sequence)
    {
        var cleanPrefix = prefix?.Trim() ?? string.Empty;
        if (cleanPrefix.Length > MaxPrefixLength)
        {
            throw new DomainException($"The invoice prefix may have at most {MaxPrefixLength} characters.");
        }

        if (sequence < 1)
        {
            throw new DomainException("Invoice numbers start at 1.");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{cleanPrefix}{localDate:yyyyMM}-{sequence:000000}");
    }
}
