using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor;

internal sealed record ActiveTableOrderInfo(
    int Id,
    int TableId,
    int OrderNumber,
    int WaiterId,
    string WaiterName,
    string? BillLetter,
    int GuestCount,
    decimal Total);

internal static class BillLetterHelper
{
    public static bool IsPrivilegedViewer(ICurrentUser currentUser) =>
        HotelPOS.Application.Features.Security.StaffScope.IsDesk(currentUser);

    public static string? Normalize(string? letter) =>
        string.IsNullOrWhiteSpace(letter) ? null : letter.Trim().ToUpperInvariant();

    public static IReadOnlyList<string> LettersForCapacity(int capacity)
    {
        var count = Math.Clamp(capacity, 1, 26);
        var letters = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            letters.Add(((char)('A' + i)).ToString());
        }

        return letters;
    }

    public static string? FirstAvailableLetter(int capacity, IEnumerable<string?> usedLetters)
    {
        var used = new HashSet<string>(
            usedLetters.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l!.Trim().ToUpperInvariant()),
            StringComparer.OrdinalIgnoreCase);

        foreach (var letter in LettersForCapacity(capacity))
        {
            if (!used.Contains(letter))
            {
                return letter;
            }
        }

        return null;
    }

    public static IReadOnlyList<BillLetterDto> BuildBillLetters(
        int capacity,
        IReadOnlyCollection<ActiveTableOrderInfo> tableOrders,
        IReadOnlyDictionary<int, List<int>> chairNumbersByOrderId,
        int? viewerUserId,
        bool isPrivileged)
    {
        var byLetter = new Dictionary<string, ActiveTableOrderInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var ord in tableOrders)
        {
            if (!string.IsNullOrWhiteSpace(ord.BillLetter) && !byLetter.ContainsKey(ord.BillLetter))
            {
                byLetter[ord.BillLetter] = ord;
            }
        }

        var result = new List<BillLetterDto>();
        foreach (var letter in LettersForCapacity(capacity))
        {
            if (!byLetter.TryGetValue(letter, out var order))
            {
                result.Add(new BillLetterDto
                {
                    Letter = letter,
                    State = BillLetterState.Free,
                });
                continue;
            }

            var isOwner = viewerUserId.HasValue && order.WaiterId == viewerUserId.Value;
            var canSeeDetails = isOwner || isPrivileged;
            chairNumbersByOrderId.TryGetValue(order.Id, out var chairs);

            result.Add(new BillLetterDto
            {
                Letter = letter,
                State = isOwner ? BillLetterState.Mine : BillLetterState.Locked,
                OrderId = canSeeDetails ? order.Id : null,
                OrderNumber = canSeeDetails ? order.OrderNumber : null,
                WaiterId = canSeeDetails ? order.WaiterId : null,
                WaiterName = canSeeDetails ? order.WaiterName : null,
                ChairNumbers = chairs ?? new List<int>(),
            });
        }

        return result;
    }

    public static ChairDto ApplyPrivacy(ChairDto chair, int? viewerUserId, bool isPrivileged)
    {
        if (chair.Status is not (ChairStatus.Occupied or ChairStatus.AwaitingBill or ChairStatus.PaidSeated))
        {
            return chair;
        }

        var isOwner = viewerUserId.HasValue && chair.WaiterId == viewerUserId.Value;
        if (isOwner || isPrivileged)
        {
            return chair;
        }

        return chair with
        {
            ActiveOrderId = null,
            ActiveOrderNumber = null,
            WaiterId = null,
            WaiterName = null,
        };
    }
}

// FPG wave 2 (BD-29): a paid party keeps its chairs until it is marked Departed. Its order is no longer "active" (no bill letter, no running
// total) but the chairs still lead to it, so the waiter can open it to confirm pickup or mark the party departed.
internal static class PaidSeatedHolders
{
    public static async Task<Dictionary<int, ActiveTableOrderInfo>> LoadAsync(
        IAppDbContext db, int? tableId, CancellationToken cancellationToken)
    {
        var rows = await (from oc in db.OrderChairs.AsNoTracking()
                          join o in db.Orders.AsNoTracking() on oc.OrderId equals o.Id
                          where oc.IsActive
                              && (tableId == null || oc.Chair!.TableId == tableId)
                              && (o.Status == OrderStatus.Paid || o.Status == OrderStatus.Completed)
                          select new
                          {
                              oc.ChairId,
                              o.Id,
                              o.OrderNumber,
                              o.WaiterId,
                              WaiterName = db.Users.Where(u => u.Id == o.WaiterId).Select(u => u.DisplayName).FirstOrDefault() ?? string.Empty,
                              o.BillLetter,
                              o.GuestCount,
                              o.TableId,
                          }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.ChairId).ToDictionary(
            g => g.Key,
            g =>
            {
                var r = g.OrderByDescending(x => x.Id).First();
                return new ActiveTableOrderInfo(r.Id, r.TableId ?? 0, r.OrderNumber, r.WaiterId, r.WaiterName, r.BillLetter, r.GuestCount, 0m);
            });
    }
}
