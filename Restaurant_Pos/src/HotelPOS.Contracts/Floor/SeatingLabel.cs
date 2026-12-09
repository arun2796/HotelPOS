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

    // Client UAT 2026-12-09 (merged tables): a party on joined tables sits on chairs of several tables, and T05-C1 and T06-C1 are two chairs.
    // Bare numbers ("Chairs 1,2,3,4,5,6") lost the second table on the bill, so the chairs are kept per table when they span more than one.
    public IReadOnlyList<TableChairs> ChairsByTable { get; init; } = Array.Empty<TableChairs>();

    public bool SpansTables => ChairsByTable.Count > 1;

    // The chairs named by table: the primary table's first, then the joined tables by code. One table only = the plain label.
    public static SeatingLabel Create(string? primaryTableCode, string? billLetter, IEnumerable<ChairRef> chairs)
    {
        var refs = chairs.Where(c => c.ChairNumber > 0 && !string.IsNullOrWhiteSpace(c.TableCode)).Distinct().ToList();
        var primary = CleanTable(primaryTableCode);
        var groups = refs
            .GroupBy(c => c.TableCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => string.Equals(g.Key, primary, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new TableChairs(g.Key, g.Select(c => c.ChairNumber).Distinct().OrderBy(n => n).ToArray()))
            .ToList();
        if (groups.Count <= 1)
        {
            return Create(primaryTableCode, billLetter, refs.Select(c => c.ChairNumber));
        }

        var plain = Create(primary ?? groups[0].TableCode, billLetter, refs.Select(c => c.ChairNumber));
        return plain.IsEmpty ? plain : plain with { Table = string.Join(" + ", groups.Select(g => g.TableCode)), ChairsByTable = groups };
    }

    public static SeatingLabel FromOrder(OrderType orderType, string? tableCode, string? billLetter, IEnumerable<ChairRef> chairs) =>
        orderType != OrderType.DineIn ? Empty : Create(tableCode, billLetter, chairs);

    // "T05:1,2,3,4;T06:1,2" for chairs on several tables (stored on a bill or a KOT); "1,2" for one table, as before.
    public string StoredChairs => SpansTables
        ? string.Join(";", ChairsByTable.Select(g => $"{g.TableCode}:{string.Join(",", g.Numbers)}"))
        : ChairsCsv(Chairs);

    // Reads either form back into chairs named by table; a plain list belongs to fallbackTable.
    public static IReadOnlyList<ChairRef> ParseChairRefs(string? stored, string? fallbackTable)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return Array.Empty<ChairRef>();
        }

        var refs = new List<ChairRef>();
        foreach (var group in stored.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = group.IndexOf(':');
            var table = colon > 0 ? group[..colon].Trim() : fallbackTable ?? string.Empty;
            foreach (var n in ParseChairsCsv(colon > 0 ? group[(colon + 1)..] : group))
            {
                refs.Add(new ChairRef(table, n));
            }
        }

        return refs;
    }

    public static IReadOnlyList<int> ParseChairsCsv(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return Array.Empty<int>();
        }

        var parsed = new List<int>();
        foreach (var part in csv.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // A stored per-table list ("T05:1,2;T06:1") still reads as numbers for callers that only need them.
            var value = part.Contains(':') ? part[(part.IndexOf(':') + 1)..] : part;
            if (int.TryParse(value, out var n) && n > 0)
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

    public string TablePart => Table is null ? string.Empty : SpansTables ? $"Tables {Table}" : $"Table {Table}";
    public string BillPart => string.IsNullOrWhiteSpace(BillLetter) ? string.Empty : $"Bill {BillLetter}";
    // Several tables: "Chairs T05: 1-4; T06: 1,2,5" (runs of three or more as a range, so a big joined party still fits a receipt line).
    public string ChairsPart => SpansTables
        ? $"Chairs {string.Join("; ", ChairsByTable.Select(g => $"{g.TableCode}: {Runs(g.Numbers)}"))}"
        : Chairs.Count > 0 ? $"Chairs {string.Join(",", Chairs)}" : string.Empty;
    public string ChairsCommaSpace => SpansTables
        ? string.Join("; ", ChairsByTable.Select(g => $"{g.TableCode}: {Runs(g.Numbers)}"))
        : Chairs.Count > 0 ? string.Join(", ", Chairs) : string.Empty;

    private static string Runs(IReadOnlyList<int> numbers)
    {
        var parts = new List<string>();
        for (var i = 0; i < numbers.Count;)
        {
            var j = i;
            while (j + 1 < numbers.Count && numbers[j + 1] == numbers[j] + 1)
            {
                j++;
            }

            parts.Add(j - i >= 2 ? $"{numbers[i]}-{numbers[j]}" : string.Join(",", numbers.Skip(i).Take(j - i + 1)));
            i = j + 1;
        }

        return string.Join(",", parts);
    }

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

        var rows = new List<(string, string)>(3) { (SpansTables ? "Tables" : "Table", Table!) };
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

// The chairs of one table in a seating label that spans joined tables (T05: 1,2,3,4).
public sealed record TableChairs(string TableCode, IReadOnlyList<int> Numbers);
