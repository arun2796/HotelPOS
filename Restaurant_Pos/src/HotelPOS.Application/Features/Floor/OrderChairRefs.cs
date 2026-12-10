using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Floor;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor;

// Client UAT 2026-12-09 (merged tables): the chairs an order holds, each named by its own table (T05-C1, T06-C1), for the seating label of
// its bill and KOTs. A party on joined tables sits on chairs of several tables; the bare numbers alone lost which table a chair is on.
internal static class OrderChairRefs
{
    public static Task<List<ChairRef>> ActiveAsync(IAppDbContext db, int orderId, CancellationToken cancellationToken) =>
        db.OrderChairs.AsNoTracking()
            .Where(oc => oc.OrderId == orderId && oc.IsActive)
            .OrderBy(oc => oc.Chair!.TableId).ThenBy(oc => oc.Chair!.Number)
            .Select(oc => new ChairRef(oc.Chair!.Table!.Code, oc.Chair.Number))
            .ToListAsync(cancellationToken);
}
