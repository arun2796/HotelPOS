using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Floor;

// What one seated group (one active order on the table) contributes to the table's status. Order is optional: it is
// only needed for an order that is not saved yet (its Id is still 0), so the table can point at it.
public sealed record GroupState(int OrderId, OrderStatus Status, int GuestCount, DateTime OpenedAtUtc, bool AnyTicketReady, Order? Order = null)
{
    // A group shows Ready as soon as one of its tickets waits for the waiter, even while other tickets still cook.
    public TableStatus TableStatus => Status switch
    {
        OrderStatus.Draft => TableStatus.Ordering,
        _ when AnyTicketReady && OrderStateMachine.IsInKitchenBand(Status) && Status != OrderStatus.Served => TableStatus.Ready,
        OrderStatus.Ready => TableStatus.Ready,
        OrderStatus.BillRequested or OrderStatus.Billed => TableStatus.Billing,
        OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.Preparing => TableStatus.Preparing,
        _ => TableStatus.Occupied,
    };
}

// The single writer of the order-derived part of a table: Status, GuestCount and CurrentOrderId (FLR-013). Every command
// that changes a group (create, submit, kitchen ticket, bill, cancel, move, merge) hands the table's active groups to
// Apply instead of poking the fields, so no group can overwrite what another group needs the table to show.
public static class TableOccupancy
{
    // Most actionable first: a Ready dish waiting for the waiter beats a bill waiting for the cashier, and so on.
    private static int Urgency(TableStatus status) => status switch
    {
        TableStatus.Ready => 5,
        TableStatus.Billing => 4,
        TableStatus.Preparing => 3,
        TableStatus.Ordering => 2,
        TableStatus.Occupied => 1,
        _ => 0,
    };

    public static TableStatus StatusOf(IEnumerable<GroupState> activeGroups) =>
        activeGroups.Select(g => g.TableStatus).OrderByDescending(Urgency).FirstOrDefault(TableStatus.Available);

    // activeGroups: the table's orders that are not Paid, Completed or Cancelled. occupiedChairCount: chairs Occupied,
    // AwaitingBill or PaidSeated. cleaningChairCount: chairs being cleaned (the table shows Cleaning once no group and no sitter
    // remains). keepSeated: the guests were seated on the table before the order, so they stay when the last group goes.
    // OutOfService and merged companion tables are left alone (a companion is billed on its primary's order).
    public static void Apply(Table table, IReadOnlyCollection<GroupState> activeGroups, int occupiedChairCount, DateTime nowUtc, bool keepSeated = false, int cleaningChairCount = 0)
    {
        if (table.Status == TableStatus.OutOfService || table.IsMerged)
        {
            return;
        }

        if (activeGroups.Count == 0)
        {
            if (occupiedChairCount > 0 || keepSeated)
            {
                table.ApplyOccupancy(TableStatus.Occupied, table.GuestCount ?? Math.Max(occupiedChairCount, 1), table.OccupiedAt ?? nowUtc, null, null);
            }
            else if (cleaningChairCount > 0)
            {
                // Everybody left and the seats are being wiped: not available until someone marks them clean.
                table.ApplyOccupancy(TableStatus.Cleaning, null, null, null, null);
            }
            else
            {
                table.ApplyOccupancy(TableStatus.Available, null, null, null, null);
            }

            return;
        }

        // CurrentOrderId stays what clients already read: the oldest group still being served (an unsaved order sorts last).
        var oldest = activeGroups
            .OrderBy(g => g.OrderId == 0 ? 1 : 0)
            .ThenBy(g => g.OpenedAtUtc)
            .ThenBy(g => g.OrderId)
            .First();
        table.ApplyOccupancy(
            StatusOf(activeGroups),
            Math.Max(activeGroups.Sum(g => g.GuestCount), 1),
            table.OccupiedAt ?? nowUtc,
            oldest.OrderId == 0 ? null : oldest.OrderId,
            oldest.Order);
    }
}
