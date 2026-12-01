using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Floor;

/// <summary>
/// Single source of truth for formatting table, bill letter, and chair seating labels
/// across bills, invoices, receipts, kitchen tickets, orders, reports, and thermal prints.
/// </summary>
public sealed record SeatingLabel(string? Table, string? BillLetter, IReadOnlyList<int> Chairs)
{
    public static SeatingLabel Empty { get; } = new(null, null, Array.Empty<int>());

    public bool IsEmpty => string.IsNullOrWhiteSpace(CleanTable(Table));

    public static SeatingLabel FromOrder(
        OrderType orderType,
        string? tableCode,
        string? billLetter = null,
        IEnumerable<int>? chairs = null)
    {
        if (orderType != OrderType.DineIn)
        {
            return Empty;
        }

        return Create(tableCode, billLetter, chairs);
    }

    public static SeatingLabel Create(string? tableCode, string? billLetter = null, IEnumerable<int>? chairs = null)
    {
        var table = CleanTable(tableCode);
        if (table is null)
        {
            return Empty;
        }

        var letter = string.IsNullOrWhiteSpace(billLetter) ? null : billLetter.Trim().ToUpperInvariant();
        var chairList = chairs?
            .Where(n => n > 0)
            .Distinct()
            .OrderBy(n => n)
            .ToArray() ?? Array.Empty<int>();

        return new SeatingLabel(table, letter, chairList);
    }

    public static IReadOnlyList<int> ParseChairsCsv(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return Array.Empty<int>();
        }

        var parsed = new List<int>();
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out var n) && n > 0)
            {
                parsed.Add(n);
            }
        }

        return parsed.Distinct().OrderBy(n => n).ToArray();
    }

    public static string ChairsCsv(IEnumerable<int>? chairs) =>
        chairs is null
            ? string.Empty
            : string.Join(",", chairs.Where(n => n > 0).Distinct().OrderBy(n => n));

    public string TablePart => Table is null ? string.Empty : $"Table {Table}";
    public string BillPart => string.IsNullOrWhiteSpace(BillLetter) ? string.Empty : $"Bill {BillLetter}";
    public string ChairsPart => Chairs.Count > 0 ? $"Chairs {string.Join(",", Chairs)}" : string.Empty;
    public string ChairsCommaSpace => Chairs.Count > 0 ? string.Join(", ", Chairs) : string.Empty;

    /// <summary>Returns e.g. "Table 01 - Bill A - Chairs 1,2", or "" for tableless Takeaway/Delivery.</summary>
    public string FormatHeader()
    {
        if (IsEmpty)
        {
            return string.Empty;
        }

        var parts = new List<string>(3) { TablePart };
        if (!string.IsNullOrEmpty(BillPart))
        {
            parts.Add(BillPart);
        }

        if (!string.IsNullOrEmpty(ChairsPart))
        {
            parts.Add(ChairsPart);
        }

        return string.Join(" - ", parts);
    }

    /// <summary>Returns detail rows: ("Table", "01"), ("Bill", "A"), ("Chairs", "1, 2").</summary>
    public IReadOnlyList<(string Label, string Value)> FormatDetailRows()
    {
        if (IsEmpty)
        {
            return Array.Empty<(string, string)>();
        }

        var rows = new List<(string, string)>(3) { ("Table", Table!) };
        if (!string.IsNullOrWhiteSpace(BillLetter))
        {
            rows.Add(("Bill", BillLetter!));
        }

        if (Chairs.Count > 0)
        {
            rows.Add(("Chairs", ChairsCommaSpace));
        }

        return rows;
    }

    /// <summary>Formats KOT header: "Table 01 - Bill A - Chairs 1,2 - Order #33 - Waiter" or "Takeaway #33 - Waiter".</summary>
    public string FormatKotHeader(OrderType orderType, int orderNumber, string? waiterName, string? fallbackChannelLabel = null)
    {
        var parts = new List<string>();
        var seating = FormatHeader();
        if (!string.IsNullOrEmpty(seating))
        {
            parts.Add(seating);
        }
        else if (!string.IsNullOrWhiteSpace(fallbackChannelLabel))
        {
            parts.Add(fallbackChannelLabel);
        }
        else if (orderType != OrderType.DineIn)
        {
            parts.Add(orderType.ToString());
        }

        parts.Add($"Order #{orderNumber}");
        if (!string.IsNullOrWhiteSpace(waiterName))
        {
            parts.Add(waiterName.Trim());
        }

        return string.Join(" - ", parts);
    }

    /// <summary>
    /// Wraps the header across 1 or 2 lines for narrow thermal widths (e.g. 58mm = 32 cols) without cutting off table/bill/chairs.
    /// </summary>
    public IReadOnlyList<string> LinesForWidth(int maxColumns)
    {
        var full = FormatHeader();
        if (string.IsNullOrEmpty(full))
        {
            return Array.Empty<string>();
        }

        if (maxColumns <= 0 || full.Length <= maxColumns)
        {
            return new[] { full };
        }

        if (!string.IsNullOrEmpty(BillPart) && !string.IsNullOrEmpty(ChairsPart))
        {
            var first = $"{TablePart} - {BillPart}";
            if (first.Length <= maxColumns && ChairsPart.Length <= maxColumns)
            {
                return new[] { first, ChairsPart };
            }
        }

        if (!string.IsNullOrEmpty(ChairsPart) && TablePart.Length <= maxColumns)
        {
            var second = string.IsNullOrEmpty(BillPart) ? ChairsPart : $"{BillPart} - {ChairsPart}";
            if (second.Length <= maxColumns)
            {
                return new[] { TablePart, second };
            }
        }

        // Fallback two-line wrap on spaces/commas without truncating characters.
        var lines = new List<string>();
        var current = string.Empty;
        foreach (var token in full.Split(' '))
        {
            if (current.Length == 0)
            {
                current = token;
            }
            else if (current.Length + 1 + token.Length <= maxColumns)
            {
                current += " " + token;
            }
            else
            {
                lines.Add(current);
                current = token;
            }
        }

        if (current.Length > 0)
        {
            lines.Add(current);
        }

        return lines;
    }

    private static string? CleanTable(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("Takeaway", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Delivery", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("TA-", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("DL-", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (trimmed.StartsWith("Table ", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[6..].Trim();
        }

        // Strip legacy split suffix like "01 (A)" if passed directly
        var parenIdx = trimmed.IndexOf(" (", StringComparison.Ordinal);
        if (parenIdx > 0)
        {
            trimmed = trimmed[..parenIdx].Trim();
        }

        return trimmed.Length == 0 ? null : trimmed;
    }
}
