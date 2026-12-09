using System.Globalization;
using System.Text;

namespace HotelPOS.Contracts.Orders;

// GET api/orders with an OrderQuery: one builder for both clients, so Windows and Android ask the server the same question.
public static class OrderQueryString
{
    public static string For(OrderQuery query)
    {
        var url = new StringBuilder("api/orders?page=").Append(query.Page.ToString(CultureInfo.InvariantCulture))
            .Append("&pageSize=").Append(query.PageSize.ToString(CultureInfo.InvariantCulture));
        Add(url, "scope", query.Scope?.ToString());
        Add(url, "orderType", query.OrderType?.ToString());
        Add(url, "status", query.Status?.ToString());
        Add(url, "tableId", query.TableId?.ToString(CultureInfo.InvariantCulture));
        Add(url, "waiterId", query.WaiterId?.ToString(CultureInfo.InvariantCulture));
        Add(url, "mine", query.Mine is true ? "true" : null);
        Add(url, "fromUtc", query.FromUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Add(url, "toUtc", query.ToUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Add(url, "search", string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim());
        return url.ToString();
    }

    private static void Add(StringBuilder url, string name, string? value)
    {
        if (value is not null)
        {
            url.Append('&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
        }
    }
}
