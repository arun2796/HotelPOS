using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Kitchen;

public sealed record KitchenChange(OrderStatus OrderBefore, OrderStatus OrderAfter, TableStatus TableBefore, TableStatus TableAfter);

// Owner decision 2026-12-05 (counter combine): the waiter and table a ticket moved by a combine was ordered for (its frozen KOT header).
public sealed record ReadyOrigin(int WaiterId, int? TableId, string? TableCode);

public sealed class KitchenSync
{
    private readonly IAppDbContext _db;
    private readonly IRealtimeNotifier _realtime;
    private readonly IClock _clock;
    private readonly TableEvents _tableEvents;
    private readonly TableOccupancyService _occupancy;

    public KitchenSync(IAppDbContext db, IRealtimeNotifier realtime, IClock clock, TableEvents tableEvents, TableOccupancyService occupancy)
    {
        _occupancy = occupancy;
        _db = db;
        _realtime = realtime;
        _clock = clock;
        _tableEvents = tableEvents;
    }

    public Task<List<KitchenOrder>> LoadTicketsAsync(int orderId, CancellationToken cancellationToken) =>
        _db.KitchenOrders.Include(k => k.Items).Where(k => k.OrderId == orderId).ToListAsync(cancellationToken);

    public Task<bool> AutoCloseEnabledAsync(CancellationToken cancellationToken) =>
        _db.BoolSettingAsync(SettingKeys.AutoCloseOnFullPayment, true, cancellationToken);

    // closeSettledOrder: pass AutoCloseEnabledAsync() from commands that finish tickets. A Paid order whose last open
    // ticket just left the kitchen is closed here, because payment alone no longer closes tickets that were not cooked.
    public async Task<KitchenChange> RecomputeAsync(Order order, IReadOnlyCollection<KitchenOrder> tickets, Table? table, CancellationToken cancellationToken, bool closeSettledOrder = false)
    {
        var orderBefore = order.Status;
        var tableBefore = table?.Status ?? TableStatus.Available;
        if (OrderStatusDeriver.Derive(tickets.Select(t => t.Status)) is { } derived)
        {
            order.ApplyKitchenStatus(derived, _clock.UtcNow);
        }

        if (closeSettledOrder && order.Status == OrderStatus.Paid && !tickets.Any(t => t.IsOpen))
        {
            order.Close(_clock.UtcNow);
        }

        // The table follows every active group (this order included), not only the one that just changed (FLR-013). A Paid order
        // whose last tickets are still being cooked is no longer a group: its party has left and the table may be seated again.
        if (table != null && OrderStateMachine.IsActive(order.Status))
        {
            await _occupancy.RecomputeAsync(table, cancellationToken);
        }

        return new KitchenChange(orderBefore, order.Status, tableBefore, table?.Status ?? TableStatus.Available);
    }

    // Call after the commit. At most one event per kind, so a single kitchen tap never floods the terminals.
    public async Task PublishAsync(
        Order order,
        Table? table,
        KitchenChange change,
        IEnumerable<KitchenOrder> created,
        IEnumerable<KitchenOrder> updated,
        IReadOnlyCollection<string> newlyReady,
        ReadyOrigin? readyOrigin = null)
    {
        var now = _clock.UtcNow;
        var tableCode = table?.Code ?? OrderChannels.TableLabel(order.OrderType, order.OrderNumber, null);
        foreach (var ticket in created)
        {
            await _realtime.PublishAsync(HubEvents.KitchenTicketCreated, new KitchenTicketCreatedEvent
            {
                OccurredAtUtc = now,
                EntityId = ticket.Id,
                EntityVersion = RowVersions.Encode(ticket.RowVersion),
                TicketId = ticket.Id,
                TicketNumber = ticket.TicketNumber,
                OrderId = order.Id,
                TableCode = tableCode,
                StationId = ticket.PreparationStationId,
                ItemCount = ticket.Items.Where(i => !i.IsCancelled).Sum(i => i.Quantity),
            }, KitchenAudiences.Created(ticket.PreparationStationId), CancellationToken.None);
        }

        foreach (var ticket in updated)
        {
            await _realtime.PublishAsync(HubEvents.KitchenTicketUpdated, new KitchenTicketUpdatedEvent
            {
                OccurredAtUtc = now,
                EntityId = ticket.Id,
                EntityVersion = RowVersions.Encode(ticket.RowVersion),
                TicketId = ticket.Id,
                TicketNumber = ticket.TicketNumber,
                OrderId = order.Id,
                TableCode = tableCode,
                StationId = ticket.PreparationStationId,
                Status = ticket.Status,
            }, KitchenAudiences.Monitoring(ticket.PreparationStationId, order.WaiterId), CancellationToken.None);
        }

        var floorAudience = new RealtimeAudience { Permissions = new[] { Permissions.KitchenPickup, Permissions.KitchenHandover }, UserIds = new[] { order.WaiterId } };
        if (newlyReady.Count > 0 && readyOrigin is not null)
        {
            // Owner decision 2026-12-05 (counter combine): the guests of a combined-in order stayed at their table, so the Ready notice names
            // that table and their waiter (the client shows a progress notice to the event's WaiterId); the combined order's owner hears it too.
            await _realtime.PublishAsync(HubEvents.OrderReady, new OrderProgressEvent
            {
                OccurredAtUtc = now,
                EntityId = order.Id,
                EntityVersion = RowVersions.Encode(order.RowVersion),
                OrderId = order.Id,
                OrderNumber = order.OrderNumber,
                TableId = readyOrigin.TableId ?? table?.Id,
                TableCode = readyOrigin.TableCode ?? tableCode,
                WaiterId = readyOrigin.WaiterId,
                Status = order.Status,
                ReadyTicketNumbers = newlyReady.ToList(),
            }, new RealtimeAudience { Permissions = floorAudience.Permissions, UserIds = new[] { readyOrigin.WaiterId, order.WaiterId } }, CancellationToken.None);
        }
        else if (newlyReady.Count > 0)
        {
            await PublishProgressAsync(HubEvents.OrderReady, order, table, floorAudience, newlyReady);
        }

        if (change.OrderAfter != change.OrderBefore)
        {
            var eventName = change.OrderAfter switch
            {
                OrderStatus.Accepted => HubEvents.OrderAccepted,
                OrderStatus.Preparing => HubEvents.OrderPreparing,
                OrderStatus.Served => HubEvents.OrderServed,
                _ => null,
            };
            if (eventName is not null)
            {
                await PublishProgressAsync(eventName, order, table, floorAudience, Array.Empty<string>());
            }
            else if (change.OrderAfter != OrderStatus.Ready)
            {
                await _realtime.PublishAsync(HubEvents.OrderUpdated, new OrderUpdatedEvent
                {
                    OccurredAtUtc = now,
                    EntityId = order.Id,
                    EntityVersion = RowVersions.Encode(order.RowVersion),
                    OrderId = order.Id,
                    OrderNumber = order.OrderNumber,
                    Status = order.Status,
                    ChangeType = OrderChangeTypes.StatusDerived,
                }, floorAudience, CancellationToken.None);
            }
        }

        if (table != null && change.TableAfter != change.TableBefore)
        {
            await _tableEvents.PublishStatusAsync(table, order.OrderNumber);
        }
    }

    private Task PublishProgressAsync(string eventName, Order order, Table? table, RealtimeAudience audience, IReadOnlyCollection<string> readyTickets) =>
        _realtime.PublishAsync(eventName, new OrderProgressEvent
        {
            OccurredAtUtc = _clock.UtcNow,
            EntityId = order.Id,
            EntityVersion = RowVersions.Encode(order.RowVersion),
            OrderId = order.Id,
            OrderNumber = order.OrderNumber,
            TableId = table?.Id,
            TableCode = table?.Code ?? OrderChannels.TableLabel(order.OrderType, order.OrderNumber, null),
            WaiterId = order.WaiterId,
            Status = order.Status,
            ReadyTicketNumbers = readyTickets.ToList(),
        }, audience, CancellationToken.None);
}

// KIT-007: who hears about a ticket. The station group (a station-bound screen) and the Kitchen role (an all-stations screen), plus
// Manager and Admin so the monitoring boards stay live (read-only for Admin; the server still refuses Admin kitchen mutations).
internal static class KitchenAudiences
{
    public static RealtimeAudience Created(int stationId) =>
        new() { StationIds = new[] { stationId }, Roles = new[] { Roles.Kitchen, Roles.Manager, Roles.Admin } };

    public static RealtimeAudience Monitoring(int stationId, int waiterId) =>
        // Phase 49 (Phase 9 gap): the cashier counter (billing.operate) hears ticket updates too, so its Ready counter list needs no 60 s poll.
        new() { StationIds = new[] { stationId }, Roles = new[] { Roles.Kitchen, Roles.Manager, Roles.Admin }, Permissions = new[] { Permissions.BillingOperate }, UserIds = new[] { waiterId } };
}

public sealed class TicketFactory
{
    private readonly IAppDbContext _db;

    public TicketFactory(IAppDbContext db)
    {
        _db = db;
    }

    // BIL-009: an order made only of no-kitchen items has no ticket to ever finish, so it is served the moment it is sent and the bill can be requested.
    public static void ServeWhenNoKitchenWork(Order order, IReadOnlyCollection<KitchenOrder> created, DateTime nowUtc)
    {
        if (created.Count == 0 && order.Status == OrderStatus.Submitted)
        {
            order.ApplyKitchenStatus(OrderStatus.Served, nowUtc);
        }
    }

    public async Task<List<KitchenOrder>> CreateAsync(Order order, int batchNumber, CancellationToken cancellationToken)
    {
        var items = order.Items.Where(i => i.BatchNumber == batchNumber && i.Status == OrderItemStatus.Sent).ToList();
        // BIL-009: a line for an item that needs no kitchen (bottled water, packed snacks) never makes a ticket.
        var menuIds = items.Select(i => i.MenuItemId).Distinct().ToList();
        var noKitchen = await _db.MenuItems.AsNoTracking()
            .Where(m => menuIds.Contains(m.Id) && !m.RequiresPreparation)
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);
        if (noKitchen.Count > 0)
        {
            items = items.Where(i => !noKitchen.Contains(i.MenuItemId)).ToList();
        }

        // One ticket per station and seat group: a seat group's status is its own, never inherited from another group's dishes.
        var byStation = items.GroupBy(i => (Station: i.PreparationStationId, Seat: i.SeatCode ?? string.Empty)).ToList();
        var stationIds = byStation.Select(g => g.Key.Station).Distinct().ToList();
        var seatGroups = byStation.Select(g => g.Key.Seat).Distinct().Count();
        var codes = await _db.PreparationStations.AsNoTracking()
            .Where(s => stationIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Code, cancellationToken);

        // KIT-010: freeze the header (table, chairs, waiter) on every ticket of this batch.
        var tableLabel = OrderChannels.TableLabel(order.OrderType, order.OrderNumber, order.Table?.Code);
        // Client UAT 2026-12-09 (merged tables): chairs of joined tables are stored by table ("T05:1-4;T06:1,2"), one table as before ("1,2").
        var chairRefs = await HotelPOS.Application.Features.Floor.OrderChairRefs.ActiveAsync(_db, order.Id, cancellationToken);
        var chairsLabel = HotelPOS.Contracts.Floor.SeatingLabel.Create(order.Table?.Code, null, chairRefs).StoredChairs;
        var waiterName = await _db.Users.AsNoTracking().Where(u => u.Id == order.WaiterId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

        var baseNumber = $"{order.OrderNumber}-{batchNumber}";
        var stationCount = stationIds.Count;
        return byStation
            .OrderBy(g => codes.GetValueOrDefault(g.Key.Station, string.Empty), StringComparer.Ordinal)
            .ThenBy(g => g.Key.Seat, StringComparer.Ordinal)
            .Select(g =>
            {
                var number = baseNumber;
                if (stationCount > 1)
                {
                    number += "-" + codes.GetValueOrDefault(g.Key.Station, g.Key.Station.ToString());
                }

                if (seatGroups > 1)
                {
                    number += "-" + (g.Key.Seat.Length == 0 ? "T" : string.Concat(SeatSelection.Parse(g.Key.Seat).Select(s => s[^1])));
                }

                var ticket = new KitchenOrder(order, batchNumber, g.Key.Station, number, g, g.Key.Seat.Length == 0 ? null : g.Key.Seat);
                ticket.SnapshotHeader(tableLabel, chairsLabel.Length == 0 ? null : chairsLabel, waiterName);
                return ticket;
            })
            .ToList();
    }
}
