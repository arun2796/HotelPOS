using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Menu.Queries;

// The ordering menu the terminals cache; answers NotModified when the caller already holds the current version.
public sealed record GetMenuQuery(int? KnownVersion) : IQuery<MenuDto>, IRequirePermission
{
    public string Permission => Permissions.MenuView;
}

internal sealed class GetMenuHandler : IQueryHandler<GetMenuQuery, MenuDto>
{
    private readonly IAppDbContext _db;
    private readonly IMenuVersionStore _versions;

    public GetMenuHandler(IAppDbContext db, IMenuVersionStore versions)
    {
        _db = db;
        _versions = versions;
    }

    public async Task<Result<MenuDto>> Handle(GetMenuQuery request, CancellationToken cancellationToken)
    {
        // Read the version first: a change committed while the menu is read only makes the next check reload.
        var version = await _versions.GetAsync(cancellationToken);
        if (request.KnownVersion == version)
        {
            return new MenuDto { Version = version, NotModified = true };
        }

        var categories = await _db.Categories.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name)
            .Select(c => new MenuCategoryDto(c.Id, c.Name, c.SortOrder, c.ParentId))
            .ToListAsync(cancellationToken);

        var groups = await _db.ModifierGroups.AsNoTracking()
            .Where(g => g.IsActive)
            .OrderBy(g => g.Name)
            .Select(g => new MenuModifierGroupDto
            {
                Id = g.Id,
                Name = g.Name,
                MinSelections = g.MinSelections,
                MaxSelections = g.MaxSelections,
                Options = g.Options
                    .Where(o => o.IsActive)
                    .OrderBy(o => o.SortOrder)
                    .ThenBy(o => o.Name)
                    .Select(o => new MenuModifierOptionDto(o.Id, o.Name, o.PriceDelta))
                    .ToList(),
            })
            .ToListAsync(cancellationToken);
        groups = groups.Where(g => MenuModifiers.CanOffer(g.Options.Count, g.MinSelections)).ToList();
        var activeGroups = groups.Select(g => g.Id).ToHashSet();

        // The charge a parcel of each item pays: its own, else the restaurant-wide one (Admin > Settings).
        var defaultPackaging = await _db.DecimalSettingAsync(SettingKeys.DefaultPackagingCharge, 0m, cancellationToken);
        var items = await _db.MenuItems.AsNoTracking()
            .Where(i => i.IsActive && i.Category!.IsActive)
            .OrderBy(i => i.SortOrder)
            .ThenBy(i => i.Name)
            .Select(i => new
            {
                i.Id,
                i.CategoryId,
                i.Name,
                i.Code,
                i.Price,
                i.TaxId,
                TaxRate = i.Tax == null ? 0m : i.Tax.RatePercent,
                i.PreparationStationId,
                i.IsAvailable,
                i.ManuallyUnavailable,
                i.PackagingCharge,
                i.StockMode,
                i.StockRemaining,
                i.ReorderLevel,
                i.RequiresPreparation,
                i.ImagePath,
                i.SortOrder,
                Groups = i.ModifierGroups.OrderBy(l => l.SortOrder).Select(l => l.ModifierGroupId).ToList(),
                Portions = i.Portions
                    .Where(p => p.IsActive)
                    .OrderByDescending(p => p.IsDefault)
                    .ThenBy(p => p.SortOrder)
                    .ThenBy(p => p.Id)
                    .Select(p => new MenuItemPortionDto { Id = p.Id, Name = p.Name, Quantity = p.Quantity, Unit = p.Unit, Price = p.Price, IsDefault = p.IsDefault, IsActive = p.IsActive, SortOrder = p.SortOrder, StockUnitsPerPortion = p.StockUnitsPerPortion })
                    .ToList(),
            })
            .ToListAsync(cancellationToken);

        return new MenuDto
        {
            Version = version,
            Categories = categories,
            ModifierGroups = groups,
            Items = items.Select(i => new MenuEntryDto
            {
                Id = i.Id,
                CategoryId = i.CategoryId,
                Name = i.Name,
                Code = i.Code,
                Price = i.Price,
                TaxId = i.TaxId,
                TaxRatePercent = i.TaxRate,
                StationId = i.PreparationStationId,
                IsAvailable = i.IsAvailable,
                ManuallyUnavailable = i.ManuallyUnavailable,
                PackagingCharge = i.PackagingCharge > 0m ? i.PackagingCharge : defaultPackaging,
                StockMode = i.StockMode,
                StockRemaining = i.StockRemaining,
                ReorderLevel = i.ReorderLevel,
                RequiresPreparation = i.RequiresPreparation,
                ImageUrl = i.ImagePath is null ? null : MenuImageRoutes.UrlFor(i.ImagePath),
                SortOrder = i.SortOrder,
                ModifierGroupIds = i.Groups.Where(activeGroups.Contains).ToList(),
                Portions = i.Portions,
            }).ToList(),
        };
    }
}
