using System.Globalization;
using System.Text;
using HotelPOS.Contracts.Reports;

namespace HotelPOS.Application.Features.Reports;

public static class ReportCsv
{
    // RFC 4180 record separator. Always CRLF, never Environment.NewLine: the same report downloaded from a server on Linux
    // must be byte-identical to one from Windows (found by the Linux CI run).
    private const string RecordEnd = "\r\n";

    // UTF-8 with BOM so Excel opens ₹ and accented names correctly; a totals row closes the file.
    public static byte[] Write<T>(IReadOnlyList<T> rows)
    {
        var columns = ReportSchema.Describe<T>();
        var builder = new StringBuilder();
        builder.Append(string.Join(",", columns.Select(c => Quote(c.Header)))).Append(RecordEnd);
        foreach (var row in rows)
        {
            builder.Append(string.Join(",", columns.Select(c => Quote(ReportSchema.Format(c.Property.GetValue(row)))))).Append(RecordEnd);
        }

        if (rows.Count > 0 && columns.Any(c => c.HasTotal))
        {
            builder.Append(string.Join(",", columns.Select((c, i) =>
                i == 0 ? Quote("Total") : c.HasTotal ? Quote(ReportSchema.Format(Total(rows, c))) : string.Empty))).Append(RecordEnd);
        }

        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(builder.ToString())).ToArray();
    }

    public static object Total<T>(IReadOnlyList<T> rows, ReportColumn column)
    {
        var type = Nullable.GetUnderlyingType(column.Property.PropertyType) ?? column.Property.PropertyType;
        if (type == typeof(int) || type == typeof(long))
        {
            return rows.Sum(r => Convert.ToInt64(column.Property.GetValue(r) ?? 0, CultureInfo.InvariantCulture));
        }

        return rows.Sum(r => Convert.ToDecimal(column.Property.GetValue(r) ?? 0m, CultureInfo.InvariantCulture));
    }

    private static string Quote(string value) =>
        value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
}
