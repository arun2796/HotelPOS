using System.Globalization;
using System.Text;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Import;

// STK-012: the menu as a CSV with exactly the import's columns (MenuImportColumns.Headers), one row per portion, so the file
// imports back as a no-op. Live stock is left blank unless asked for: a re-import must not rewrite counts mid-service (STK-007).
// The first row of an item carries the item-level columns; the further portion rows carry only Category, Item name and the portion columns.
public sealed record ExportMenuQuery(bool IncludeStock = false) : IQuery<ExportFile>, IRequirePermission
{
    public string Permission => Permissions.ImportRun;
}

internal sealed class ExportMenuHandler : IQueryHandler<ExportMenuQuery, ExportFile>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;

    public ExportMenuHandler(IAppDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<ExportFile>> Handle(ExportMenuQuery request, CancellationToken cancellationToken)
    {
        var items = await _db.MenuItems.AsNoTracking()
            .Include(i => i.Category).Include(i => i.Tax).Include(i => i.PreparationStation).Include(i => i.Portions)
            .Include(i => i.ModifierGroups).ThenInclude(l => l.ModifierGroup).ThenInclude(g => g!.Options)
            .Where(i => i.IsActive)
            .OrderBy(i => i.Category!.SortOrder).ThenBy(i => i.Category!.Name).ThenBy(i => i.SortOrder).ThenBy(i => i.Name)
            .ToListAsync(cancellationToken);

        // Phase 49 (STK-012): two export-only columns after the import columns. "Category" stays the dish's own category (the subcategory when it
        // has a parent) so the file still imports back as a no-op; "Parent category" names the top-level one. "Image file" is the file name only.
        var categoryNames = await _db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var headers = MenuImportColumns.Headers.Concat(new[] { "Parent category", "Image file" }).ToList();
        var text = new StringBuilder();
        text.AppendLine(string.Join(",", headers.Select(Quote)));
        foreach (var item in items)
        {
            var portions = item.Portions.OrderBy(p => p.SortOrder).ThenBy(p => p.Id).ToList();
            var modifiers = string.Join("; ", item.ModifierGroups.OrderBy(l => l.SortOrder)
                .Where(l => l.ModifierGroup is { IsActive: true })
                .Select(l => l.ModifierGroup!.Name + ": " + string.Join(", ", l.ModifierGroup.Options.Where(o => o.IsActive).OrderBy(o => o.SortOrder)
                    .Select(o => o.PriceDelta == 0m ? o.Name : o.Name + " " + (o.PriceDelta > 0 ? "+" : string.Empty) + Number(o.PriceDelta)))));

            for (var i = 0; i < Math.Max(1, portions.Count); i++)
            {
                var p = portions.Count == 0 ? null : portions[i];
                var first = i == 0;
                var counted = request.IncludeStock && first && item.IsStockTracked;
                var cells = new[]
                {
                    item.Category!.Name,
                    item.Name,
                    p?.Name ?? "Regular",
                    p?.Quantity is { } q ? Number(q) : string.Empty,
                    p?.Unit ?? string.Empty,
                    Number(p?.Price ?? item.Price),
                    p is null || p.IsDefault ? "Yes" : "No",
                    p is null || p.IsActive ? "Yes" : "No",
                    first && item.Tax is { } tax ? Number(tax.RatePercent) : string.Empty,
                    first ? item.PreparationStation?.Name ?? string.Empty : string.Empty,
                    first ? item.Code ?? string.Empty : string.Empty,
                    first ? Number(item.PackagingCharge) : string.Empty,
                    first ? item.Description ?? string.Empty : string.Empty,
                    first ? item.HsnSac ?? string.Empty : string.Empty,
                    first ? item.SortOrder.ToString(CultureInfo.InvariantCulture) : string.Empty,
                    first ? (item.ManuallyUnavailable ? "No" : "Yes") : string.Empty,
                    counted ? (item.StockMode == StockTrackingMode.Approximate ? "Approx" : "Exact") : string.Empty,
                    counted ? (item.StockRemaining ?? 0).ToString(CultureInfo.InvariantCulture) : string.Empty,
                    first ? item.ReorderLevel?.ToString(CultureInfo.InvariantCulture) ?? string.Empty : string.Empty,
                    first ? modifiers : string.Empty,
                    item.Category.ParentId is { } parentId && categoryNames.TryGetValue(parentId, out var parentName) ? parentName : string.Empty,
                    first && item.ImagePath is { Length: > 0 } image ? Path.GetFileName(image) : string.Empty,
                };
                text.AppendLine(string.Join(",", cells.Select(Quote)));
            }
        }

        // UTF-8 with BOM so Excel opens the file with the right characters.
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text.ToString())).ToArray();
        var name = $"menu-export-{_clock.UtcNow:yyyyMMdd-HHmm}.csv";
        return new ExportFile(bytes, "text/csv; charset=utf-8", name);
    }

    private static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Quote(string value) =>
        value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
}
