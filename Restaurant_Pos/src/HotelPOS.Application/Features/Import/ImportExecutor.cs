using System.Text.Json;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Features.Menu;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Administration;
using HotelPOS.Domain.Customers;
using HotelPOS.Domain.Menu;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Import;

// Writes a validated plan and undoes the latest batch. Runs inside the command's transaction; every row it creates or
// changes is recorded on the batch (with the values before the change) so that Undo can put things back.
internal sealed class ImportExecutor
{
    private const string TCategory = "Category";
    private const string TTax = "Tax";
    private const string TStation = "Station";
    private const string TGroup = "ModifierGroup";
    private const string TOption = "ModifierOption";
    private const string TItem = "MenuItem";
    private const string TStockMovement = "StockMovement";
    private const string TCustomer = "Customer";

    private static readonly JsonSerializerOptions Json = new();

    private readonly IAppDbContext _db;
    private readonly MenuChanges _menuChanges;

    public ImportExecutor(IAppDbContext db, MenuChanges menuChanges)
    {
        _db = db;
        _menuChanges = menuChanges;
    }

    private sealed record ActiveBefore(bool IsActive);

    private sealed record OptionBefore(decimal PriceDelta, bool IsActive);

    private sealed record PortionBefore(
        int Id, string Name, decimal? Quantity, string? Unit, decimal Price, bool IsDefault, bool IsActive, int SortOrder);

    private sealed record ItemBefore(
        int CategoryId, string Name, string? Code, string? Description, decimal Price, int? TaxId, int StationId, int SortOrder, string? HsnSac, bool IsActive,
        int[] GroupIds, decimal PackagingCharge, bool IsAvailable, StockTrackingMode StockMode, int? StockOpening, int? StockRemaining, int? ReorderLevel,
        PortionBefore[] Portions, bool ManuallyUnavailable = false);

    private sealed record CustomerBefore(string Name, string? Phone, string? Email, string? Gstin, string? LegalName, string? StateCode, string? Address, bool IsActive);

    // resetStock (STK-007): false keeps the live count of dishes that are already counted; the sheet's stock columns only
    // set up dishes that are new or not counted yet.
    public async Task ApplyMenuAsync(ImportBatch batch, IReadOnlyList<MenuRowData> rows, bool resetStock, CancellationToken cancellationToken)
    {
        var defaultTaxId = await ImportPlanner.DefaultTaxIdAsync(_db, cancellationToken);
        var categories = (await _db.Categories.ToListAsync(cancellationToken)).GroupBy(c => c.Name.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var taxes = await _db.Taxes.ToListAsync(cancellationToken);
        var stations = await _db.PreparationStations.ToListAsync(cancellationToken);
        var groups = (await _db.ModifierGroups.Include(g => g.Options).ToListAsync(cancellationToken)).ToDictionary(g => g.Name.ToUpperInvariant(), g => g);
        var defaultStation = stations.Where(s => s.IsActive).OrderBy(s => s.SortOrder).ThenBy(s => s.Id).FirstOrDefault();

        // Categories, taxes and stations the rows name.
        var newCategories = new List<Category>();
        var reactivated = new List<Category>();
        foreach (var name in rows.Select(r => r.Category).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!categories.TryGetValue(name.ToUpperInvariant(), out var category))
            {
                category = new Category(name, (categories.Count + 1) * 10);
                categories[name.ToUpperInvariant()] = category;
                newCategories.Add(category);
                _db.Categories.Add(category);
            }
            else if (!category.IsActive)
            {
                reactivated.Add(category);
            }
        }

        var newTaxes = new List<Tax>();
        foreach (var rate in rows.Where(r => r.TaxRate is not null).Select(r => r.TaxRate!.Value).Distinct())
        {
            if (taxes.All(t => t.RatePercent != rate))
            {
                var label = rate.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                var code = ("GST" + label.Replace('.', '_'));
                while (taxes.Any(t => t.Code == code) || newTaxes.Any(t => t.Code == code))
                {
                    code += "X";
                }

                var tax = new Tax($"GST {label}%", code, rate);
                newTaxes.Add(tax);
                taxes.Add(tax);
                _db.Taxes.Add(tax);
            }
        }

        var newStations = new List<PreparationStation>();
        foreach (var name in rows.Where(r => r.Station is not null).Select(r => r.Station!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!stations.Any(s => Same(s.Name, name) || Same(s.Code, name)))
            {
                var code = new string(name.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(10).ToArray());
                code = code.Length == 0 ? "STN" : code;
                while (stations.Any(s => s.Code == code))
                {
                    code = (code.Length > 17 ? code[..17] : code) + "X";
                }

                var station = new PreparationStation(name, code, (stations.Count + 1) * 10);
                newStations.Add(station);
                stations.Add(station);
                _db.PreparationStations.Add(station);
            }
        }

        // Modifier groups: every option a group gets across the rows.
        var wanted = new Dictionary<string, (string Name, Dictionary<string, ModifierOptionSpec> Options)>();
        foreach (var group in rows.SelectMany(r => r.Modifiers))
        {
            var key = group.Name.ToUpperInvariant();
            if (!wanted.TryGetValue(key, out var entry))
            {
                entry = (group.Name, new Dictionary<string, ModifierOptionSpec>());
                wanted[key] = entry;
            }

            foreach (var option in group.Options)
            {
                entry.Options[option.Name.ToUpperInvariant()] = option;
            }
        }

        var newGroups = new List<ModifierGroup>();
        foreach (var (key, entry) in wanted)
        {
            if (!groups.ContainsKey(key))
            {
                var group = new ModifierGroup(entry.Name, 0, Math.Max(1, entry.Options.Count));
                groups[key] = group;
                newGroups.Add(group);
                _db.ModifierGroups.Add(group);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        foreach (var category in reactivated)
        {
            batch.Add(TCategory, category.Id, ImportAction.Updated, Serialize(new ActiveBefore(false)));
            category.Activate();
        }

        foreach (var category in newCategories) { batch.Add(TCategory, category.Id, ImportAction.Created, null); }
        foreach (var tax in newTaxes) { batch.Add(TTax, tax.Id, ImportAction.Created, null); }
        foreach (var station in newStations) { batch.Add(TStation, station.Id, ImportAction.Created, null); }
        foreach (var group in newGroups) { batch.Add(TGroup, group.Id, ImportAction.Created, null); }

        var newOptions = new List<ModifierOption>();
        foreach (var (key, entry) in wanted)
        {
            var group = groups[key];
            var order = group.Options.Count;
            foreach (var spec in entry.Options.Values)
            {
                var existing = group.Options.FirstOrDefault(o => Same(o.Name, spec.Name));
                if (existing is null)
                {
                    var option = new ModifierOption(group.Id, spec.Name, spec.Delta, ++order * 10);
                    newOptions.Add(option);
                    _db.ModifierOptions.Add(option);
                }
                else if (existing.PriceDelta != spec.Delta || !existing.IsActive)
                {
                    batch.Add(TOption, existing.Id, ImportAction.Updated, Serialize(new OptionBefore(existing.PriceDelta, existing.IsActive)));
                    existing.Update(existing.Name, spec.Delta, existing.SortOrder);
                    existing.Activate();
                }
            }
        }

        // Items.
        var categoryIds = categories.Values.Select(c => c.Id).ToList();
        var items = await _db.MenuItems.Include(i => i.ModifierGroups).Include(i => i.Portions).Where(i => categoryIds.Contains(i.CategoryId)).ToListAsync(cancellationToken);
        var itemsByKey = items.GroupBy(i => (i.CategoryId, i.Name.ToUpperInvariant())).ToDictionary(g => g.Key, g => g.First());
        var createdItems = new List<MenuItem>();
        var pendingStockMovements = new List<(MenuItem Item, int Previous, int Now, StockMovementType Type, string Remarks)>();
        var stockTouched = new HashSet<MenuItem>();
        var sort = 0;
        foreach (var row in rows)
        {
            sort++;
            var category = categories[row.Category.ToUpperInvariant()];
            var tax = row.TaxRate is { } rate
                ? taxes.First(t => t.RatePercent == rate)
                : row.TaxName is { } taxName ? taxes.First(t => Same(t.Name, taxName)) : null;
            var station = row.Station is null
                ? defaultStation!
                : stations.First(s => Same(s.Name, row.Station) || Same(s.Code, row.Station));
            var groupIds = row.Modifiers.Select(m => groups[m.Name.ToUpperInvariant()].Id).ToList();

            if (itemsByKey.TryGetValue((category.Id, row.Item.ToUpperInvariant()), out var item))
            {
                batch.Add(TItem, item.Id, ImportAction.Updated, Serialize(new ItemBefore(
                    item.CategoryId, item.Name, item.Code, item.Description, item.Price, item.TaxId, item.PreparationStationId,
                    item.SortOrder, item.HsnSac, item.IsActive,
                    item.ModifierGroups.OrderBy(l => l.SortOrder).Select(l => l.ModifierGroupId).ToArray(),
                    item.PackagingCharge, item.IsAvailable, item.StockMode, item.StockOpening, item.StockRemaining, item.ReorderLevel,
                    item.Portions.OrderBy(p => p.SortOrder).ThenBy(p => p.Id)
                        .Select(p => new PortionBefore(p.Id, p.Name, p.Quantity, p.Unit, p.Price, p.IsDefault, p.IsActive, p.SortOrder)).ToArray(),
                    item.ManuallyUnavailable)));
                item.Update(category.Id, item.Name, row.Code ?? item.Code, row.Description ?? item.Description, row.Price, tax?.Id ?? item.TaxId, station.Id, row.SortOrder ?? item.SortOrder);
                if (row.Hsn is not null) { item.SetHsnSac(row.Hsn); }
                if (row.PackingCharge is { } packing) { item.SetPackagingCharge(packing); }
                if (row.HasExplicitPortions) { item.SetPortions(ToPortionSpecs(row, item.Portions)); }
                if (groupIds.Count > 0) { item.SetModifierGroups(groupIds); }
                if (row.StockMode is { } stockMode && (resetStock || !item.IsStockTracked))
                {
                    var previous = item.StockRemaining ?? 0;
                    var wasTracked = item.IsStockTracked;
                    item.ConfigureStock(stockMode, stockMode == StockTrackingMode.None ? null : row.StockCount);
                    stockTouched.Add(item);
                    if (stockMode != StockTrackingMode.None)
                    {
                        pendingStockMovements.Add((item, previous, item.StockRemaining ?? 0, StockMovementType.Opening, "Opening stock set (import)"));
                    }
                    else if (wasTracked)
                    {
                        pendingStockMovements.Add((item, previous, 0, StockMovementType.Adjustment, "Tracking turned off (import)"));
                    }
                }

                if (row.ReorderLevel is { } reorder) { item.SetReorderLevel(reorder); }

                // STK-004: the sheet's Available column is the manual switch. A "Yes" does not switch a dish back on that the kitchen
                // switched off during service, unless stock is being reset; "No" always switches it off.
                if (row.IsAvailable is { } available && (!available || resetStock || !item.ManuallyUnavailable))
                {
                    item.SetAvailability(available);
                    stockTouched.Add(item);
                }

                item.Activate();
            }
            else
            {
                // BD-22: a blank Tax takes the default tax (the planner already refused the row when none is set).
                item = new MenuItem(category.Id, row.Item, row.Code, row.Description, row.Price, tax?.Id ?? defaultTaxId, station.Id, row.SortOrder ?? Math.Min(sort, 9999));
                item.SetHsnSac(row.Hsn);
                if (row.PackingCharge is { } packing) { item.SetPackagingCharge(packing); }
                if (row.HasExplicitPortions) { item.SetPortions(ToPortionSpecs(row, null)); }
                item.SetModifierGroups(groupIds);
                if (row.StockMode is { } stockMode && stockMode != StockTrackingMode.None)
                {
                    item.ConfigureStock(stockMode, row.StockCount);
                    stockTouched.Add(item);
                    pendingStockMovements.Add((item, 0, item.StockRemaining ?? 0, StockMovementType.Opening, "Opening stock set (import)"));
                }

                if (row.ReorderLevel is { } reorder) { item.SetReorderLevel(reorder); }
                if (row.IsAvailable is { } available) { item.SetAvailability(available); stockTouched.Add(item); }

                createdItems.Add(item);
                _db.MenuItems.Add(item);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        foreach (var option in newOptions) { batch.Add(TOption, option.Id, ImportAction.Created, null); }
        foreach (var item in createdItems) { batch.Add(TItem, item.Id, ImportAction.Created, null); }
        if (pendingStockMovements.Count > 0)
        {
            var movements = new List<StockMovement>(pendingStockMovements.Count);
            foreach (var (item, previous, now, type, remarks) in pendingStockMovements)
            {
                var movement = new StockMovement(item.Id, type, previous, now - previous, now, null, remarks);
                movements.Add(movement);
                _db.StockMovements.Add(movement);
            }

            await _db.SaveChangesAsync(cancellationToken);
            foreach (var movement in movements) { batch.Add(TStockMovement, movement.Id, ImportAction.Created, null); }
        }

        // Phase 49 (STK-005/006): the dishes whose count or switch the import touched also go out as StockChanged, so live clients patch them in place.
        await _menuChanges.SaveAsync(cancellationToken, stockTouched.Select(i => i.Id).Where(id => id > 0).ToList());
    }

    public async Task ApplyCustomersAsync(ImportBatch batch, IReadOnlyList<CustomerRowData> rows, CancellationToken cancellationToken)
    {
        var existing = await _db.Customers.ToListAsync(cancellationToken);
        var created = new List<Customer>();
        foreach (var row in rows)
        {
            var customer = existing.FirstOrDefault(c => row.Phone is not null ? c.Phone == row.Phone
                : row.Gstin is not null ? c.Gstin == row.Gstin
                : Same(c.Name, row.Name));
            if (customer is null)
            {
                customer = new Customer(row.Name, row.Phone, row.Email, row.Gstin, row.LegalName, row.StateCode, row.Address);
                existing.Add(customer);
                created.Add(customer);
                _db.Customers.Add(customer);
            }
            else
            {
                batch.Add(TCustomer, customer.Id, ImportAction.Updated, Serialize(new CustomerBefore(
                    customer.Name, customer.Phone, customer.Email, customer.Gstin, customer.LegalName, customer.StateCode, customer.Address, customer.IsActive)));
                customer.Update(row.Name, row.Phone ?? customer.Phone, row.Email ?? customer.Email, row.Gstin ?? customer.Gstin,
                    row.LegalName ?? customer.LegalName, row.StateCode ?? customer.StateCode, row.Address ?? customer.Address);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        foreach (var customer in created) { batch.Add(TCustomer, customer.Id, ImportAction.Created, null); }
    }

    public async Task UndoAsync(ImportBatch batch, CancellationToken cancellationToken)
    {
        // STK-005: the ledger is never rewritten. What the import did to each count (the sum of its own rows) is taken back with one
        // compensating row, so sales made since the import stay in the count and the ledger still adds up.
        var movementIds = batch.Entries.Where(e => e.EntityType == TStockMovement).Select(e => e.EntityId).ToList();
        var importDeltas = movementIds.Count == 0
            ? new Dictionary<int, int>()
            : (await _db.StockMovements.AsNoTracking().Where(m => movementIds.Contains(m.Id)).Select(m => new { m.MenuItemId, Changed = m.QuantityChanged }).ToListAsync(cancellationToken))
                .GroupBy(m => m.MenuItemId).ToDictionary(g => g.Key, g => g.Sum(m => m.Changed));

        var previous = string.Empty;
        foreach (var entry in batch.Entries.OrderByDescending(e => e.Seq))
        {
            // Rows of one type are undone together; later queries must see the deletes of the earlier type.
            if (entry.EntityType != previous)
            {
                await _db.SaveChangesAsync(cancellationToken);
                previous = entry.EntityType;
            }

            if (entry.Action == ImportAction.Created)
            {
                await RemoveAsync(entry, cancellationToken);
            }
            else
            {
                await RestoreAsync(entry, batch.Id, importDeltas, cancellationToken);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        if (batch.Kind == ImportKind.Menu)
        {
            await _menuChanges.SaveAsync(cancellationToken, importDeltas.Keys.ToList());
        }
    }

    private async Task RemoveAsync(ImportEntry entry, CancellationToken cancellationToken)
    {
        var id = entry.EntityId;
        switch (entry.EntityType)
        {
            case TStockMovement:
                // STK-005: a ledger row is never deleted; the item's compensating row is written when its state is restored.
                break;
            case TItem:
                if (await _db.MenuItems.FirstOrDefaultAsync(i => i.Id == id, cancellationToken) is { } item)
                {
                    if (await _db.OrderItems.AnyAsync(o => o.MenuItemId == id, cancellationToken)
                        || await _db.StockMovements.AnyAsync(m => m.MenuItemId == id, cancellationToken)) { item.Deactivate(); } else { _db.MenuItems.Remove(item); }
                }

                break;
            case TOption:
                if (await _db.ModifierOptions.FirstOrDefaultAsync(o => o.Id == id, cancellationToken) is { } option)
                {
                    if (await _db.OrderItems.AnyAsync(o => o.Modifiers.Any(m => m.ModifierOptionId == id), cancellationToken)) { option.Deactivate(); } else { _db.ModifierOptions.Remove(option); }
                }

                break;
            case TGroup:
                if (await _db.ModifierGroups.Include(g => g.Options).FirstOrDefaultAsync(g => g.Id == id, cancellationToken) is { } group)
                {
                    if (await _db.MenuItemModifierGroups.AnyAsync(l => l.ModifierGroupId == id, cancellationToken) || group.Options.Count > 0) { group.Deactivate(); } else { _db.ModifierGroups.Remove(group); }
                }

                break;
            case TStation:
                if (await _db.PreparationStations.FirstOrDefaultAsync(s => s.Id == id, cancellationToken) is { } station)
                {
                    if (await _db.MenuItems.AnyAsync(i => i.PreparationStationId == id, cancellationToken)
                        || await _db.Devices.AnyAsync(d => d.StationId == id, cancellationToken)
                        || await _db.KitchenOrders.AnyAsync(k => k.PreparationStationId == id, cancellationToken)) { station.Deactivate(); } else { _db.PreparationStations.Remove(station); }
                }

                break;
            case TTax:
                if (await _db.Taxes.FirstOrDefaultAsync(t => t.Id == id, cancellationToken) is { } tax)
                {
                    if (await _db.MenuItems.AnyAsync(i => i.TaxId == id, cancellationToken)) { tax.Deactivate(); } else { _db.Taxes.Remove(tax); }
                }

                break;
            case TCategory:
                if (await _db.Categories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken) is { } category)
                {
                    if (await _db.MenuItems.AnyAsync(i => i.CategoryId == id, cancellationToken)) { category.Deactivate(); } else { _db.Categories.Remove(category); }
                }

                break;
            case TCustomer:
                if (await _db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken) is { } customer)
                {
                    _db.Customers.Remove(customer);
                }

                break;
        }
    }

    private async Task RestoreAsync(ImportEntry entry, int batchId, IReadOnlyDictionary<int, int> importDeltas, CancellationToken cancellationToken)
    {
        var id = entry.EntityId;
        switch (entry.EntityType)
        {
            case TCategory when await _db.Categories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken) is { } category:
                if (!Deserialize<ActiveBefore>(entry).IsActive) { category.Deactivate(); }
                break;
            case TOption when await _db.ModifierOptions.FirstOrDefaultAsync(o => o.Id == id, cancellationToken) is { } option:
                var before = Deserialize<OptionBefore>(entry);
                option.Update(option.Name, before.PriceDelta, option.SortOrder);
                if (before.IsActive) { option.Activate(); } else { option.Deactivate(); }
                break;
            case TItem when await _db.MenuItems.Include(i => i.ModifierGroups).Include(i => i.Portions).FirstOrDefaultAsync(i => i.Id == id, cancellationToken) is { } item:
                var b = Deserialize<ItemBefore>(entry);
                item.Update(b.CategoryId, b.Name, b.Code, b.Description, b.Price, b.TaxId, b.StationId, b.SortOrder);
                item.SetHsnSac(b.HsnSac);
                item.SetPackagingCharge(b.PackagingCharge);
                if (b.Portions is { Length: > 0 })
                {
                    var specs = b.Portions.Select(pb =>
                    {
                        var keepId = item.Portions.Any(p => p.Id == pb.Id) ? pb.Id : (int?)null;
                        return new PortionSpec(keepId, pb.Name, pb.Quantity, pb.Unit, pb.Price, pb.IsDefault, pb.IsActive, pb.SortOrder);
                    }).ToList();
                    item.SetPortions(specs);
                }

                item.SetModifierGroups(b.GroupIds);
                item.SetReorderLevel(b.ReorderLevel);
                RestoreStock(item, b, batchId, importDeltas.GetValueOrDefault(item.Id), importDeltas.ContainsKey(item.Id));
                if (b.IsActive) { item.Activate(); } else { item.Deactivate(); }
                break;
            case TCustomer when await _db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken) is { } customer:
                var c = Deserialize<CustomerBefore>(entry);
                customer.Update(c.Name, c.Phone, c.Email, c.Gstin, c.LegalName, c.StateCode, c.Address);
                break;
        }
    }

    // Puts the stock settings back as they were before the import without losing what happened since (STK-005).
    private void RestoreStock(MenuItem item, ItemBefore b, int batchId, int importDelta, bool importTouchedStock)
    {
        if (!importTouchedStock)
        {
            // The import left the count alone: keep the live count and mode, only the manual switch goes back.
            item.RestoreStockState(item.StockMode, item.StockOpening, item.StockRemaining, item.IsAvailable, b.ManuallyUnavailable);
            item.RefreshAvailability();
            return;
        }

        var current = item.StockRemaining ?? 0;
        var countedNow = item.IsStockTracked;
        var wasCounted = b.StockMode != StockTrackingMode.None && b.StockRemaining is not null;
        var target = wasCounted ? Math.Max(0, current - importDelta) : 0;
        if (wasCounted)
        {
            item.RestoreStockState(b.StockMode, b.StockOpening, target, b.IsAvailable, b.ManuallyUnavailable);
        }
        else
        {
            item.RestoreStockState(StockTrackingMode.None, null, null, b.IsAvailable, b.ManuallyUnavailable);
        }

        item.RefreshAvailability();
        if (target != current || wasCounted != countedNow)
        {
            _db.StockMovements.Add(new StockMovement(item.Id, StockMovementType.Adjustment, current, target - current, target, null, $"Import #{batchId} undone"));
        }
    }

    private static List<PortionSpec> ToPortionSpecs(MenuRowData row, IReadOnlyCollection<MenuItemPortion>? existing)
    {
        var defaultRow = row.Portions.FirstOrDefault(p => p.IsDefault == true && p.IsActive)
            ?? row.Portions.FirstOrDefault(p => p.IsActive)
            ?? row.Portions[0];

        var specs = new List<PortionSpec>(row.Portions.Count);
        for (var i = 0; i < row.Portions.Count; i++)
        {
            var p = row.Portions[i];
            var name = string.IsNullOrWhiteSpace(p.Name) ? "Regular" : p.Name.Trim();
            var matchId = existing?.FirstOrDefault(e => Same(e.Name, name))?.Id;
            specs.Add(new PortionSpec(matchId, name, p.Quantity, p.Unit, p.Price, ReferenceEquals(p, defaultRow), p.IsActive, i + 1));
        }

        return specs;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    private static T Deserialize<T>(ImportEntry entry) => JsonSerializer.Deserialize<T>(entry.Before!, Json)!;
}
