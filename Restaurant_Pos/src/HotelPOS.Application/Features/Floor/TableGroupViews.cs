using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Enums;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor;

// What the map and the table details say about joined tables (MT3): the group of each table that sits in one with at least one other table,
// the codes of all its tables (primary first) and the shared order. The caller applies its own visibility rules to the order.
internal sealed record GroupView(int GroupId, int PrimaryTableId, int? PrimaryOrderId, IReadOnlyList<string> Codes);

internal static class TableGroupViews
{
    public static async Task<Dictionary<int, GroupView>> LoadAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.TableGroupMembers.AsNoTracking()
            .Where(m => m.LeftAtUtc == null && m.Group!.Status == TableGroupStatus.Active)
            .Select(m => new { m.TableGroupId, m.TableId, m.IsPrimary, Code = m.Table!.Code, m.Group!.PrimaryTableId, m.Group.PrimaryOrderId })
            .ToListAsync(cancellationToken);
        var views = new Dictionary<int, GroupView>();
        foreach (var group in rows.GroupBy(r => r.TableGroupId).Where(g => g.Count() > 1))
        {
            var first = group.First();
            var codes = group.OrderBy(r => r.IsPrimary ? 0 : 1).ThenBy(r => r.Code, StringComparer.OrdinalIgnoreCase).Select(r => r.Code).ToList();
            var view = new GroupView(group.Key, first.PrimaryTableId, first.PrimaryOrderId, codes);
            foreach (var member in group)
            {
                views[member.TableId] = view;
            }
        }

        return views;
    }
}
