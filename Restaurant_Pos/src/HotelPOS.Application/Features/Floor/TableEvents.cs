using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Application.Features.Floor;

public sealed class TableEvents
{
    private readonly IRealtimeNotifier _realtime;
    private readonly IClock _clock;

    public TableEvents(IRealtimeNotifier realtime, IClock clock)
    {
        _realtime = realtime;
        _clock = clock;
    }

    // Call after the commit. Not tied to the request: a client that hung up must not stop others from being notified.
    // orderNumber is accepted for the callers that have it; it is deliberately not broadcast.
    public Task PublishStatusAsync(Table table, int? orderNumber = null) =>
        _realtime.PublishAsync(HubEvents.TableStatusChanged, new TableStatusChangedEvent
        {
            OccurredAtUtc = _clock.UtcNow,
            EntityId = table.Id,
            EntityVersion = RowVersions.Encode(table.RowVersion),
            TableId = table.Id,
            TableCode = table.Code,
            Status = table.Status,
            GuestCount = table.GuestCount,
            OccupiedAtUtc = table.OccupiedAt,
            // This event goes to every terminal and every role: it says what the table looks like, never which order or bill sits there (FLR-025).
            // Who is seated comes from the table query, which masks other waiters' groups. OrderId/OrderNumber stay null for older clients.
            OrderId = null,
            OrderNumber = null,
            MergedIntoTableId = table.MergedIntoTableId,
            MergedIntoTableCode = table.MergedInto?.Code,
            MergedTableCodes = table.MergedTables.Select(t => t.Code).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList(),
        },RealtimeAudience.All, CancellationToken.None);

    public async Task PublishChairChangesAsync(
        IEnumerable<Chair> chairs,
        string tableCode,
        int? orderId = null,
        int? orderNumber = null,
        string? waiterName = null,
        int? reservationId = null,
        string? billLetter = null)
    {
        var list = chairs.ToList();
        var chairNumbers = list.Select(c => c.Number).OrderBy(n => n).ToList();
        var now = _clock.UtcNow;
        foreach (var chair in list)
        {
            await _realtime.PublishAsync(HubEvents.ChairStatusChanged, new ChairStatusChangedEvent
            {
                OccurredAtUtc = now,
                EntityId = chair.Id,
                EntityVersion = RowVersions.Encode(chair.RowVersion),
                TableId = chair.TableId,
                TableCode = tableCode,
                BillLetter = billLetter,
                ChairNumbers = chairNumbers,
                ChairId = chair.Id,
                ChairNumber = chair.Number,
                Status = chair.Status,
                // Never broadcast order number or waiter details over the public hub event.
                OrderId = null,
                OrderNumber = null,
                WaiterName = null,
                ReservationId = reservationId,
            }, RealtimeAudience.All, CancellationToken.None);
        }
    }

    public Task PublishGroupDepartedAsync(int orderId, Table table, IReadOnlyCollection<Chair> chairs) =>
        _realtime.PublishAsync(HubEvents.GroupDeparted, new GroupDepartedEvent
        {
            OccurredAtUtc = _clock.UtcNow,
            EntityId = orderId,
            OrderId = orderId,
            TableId = table.Id,
            TableCode = table.Code,
            ChairIds = chairs.Select(c => c.Id).ToList(),
            ChairNumbers = chairs.Select(c => c.Number).OrderBy(n => n).ToList(),
        }, RealtimeAudience.ForRoles(Roles.Admin, Roles.Manager, Roles.Cashier, Roles.Waiter), CancellationToken.None);

    // After the commit. Names no order (FLR-025); older clients keep listening to TableJoined, which is raised next to it.
    internal Task PublishGroupChangedAsync(GroupSnapshot group, bool active) =>
        _realtime.PublishAsync(HubEvents.TableGroupChanged, new TableGroupChangedEvent
        {
            OccurredAtUtc = _clock.UtcNow,
            EntityId = group.GroupId,
            GroupId = group.GroupId,
            PrimaryTableId = group.PrimaryTableId,
            PrimaryTableCode = group.PrimaryTableCode,
            TableIds = group.TableIds,
            TableCodes = group.TableCodes,
            PrimaryOrderId = null,
            Active = active,
        }, RealtimeAudience.All, CancellationToken.None);

    public Task PublishTableJoinedAsync(int primaryTableId, string primaryTableCode, int? parentOrderId, IReadOnlyList<int> tableIds, IReadOnlyList<string> tableCodes, bool joined) =>
        _realtime.PublishAsync(HubEvents.TableJoined, new TableJoinedEvent
        {
            OccurredAtUtc = _clock.UtcNow,
            EntityId = primaryTableId,
            PrimaryTableId = primaryTableId,
            PrimaryTableCode = primaryTableCode,
            ParentOrderId = parentOrderId,
            TableIds = tableIds,
            TableCodes = tableCodes,
            Joined = joined,
        }, RealtimeAudience.All, CancellationToken.None);
}
