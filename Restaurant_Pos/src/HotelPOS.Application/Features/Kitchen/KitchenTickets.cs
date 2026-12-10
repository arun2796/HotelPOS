using System.Globalization;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Kitchen;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Kitchen;

// Steps shared by the kitchen ticket commands and queries.
internal sealed class KitchenTickets
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly KitchenSync _sync;

    public KitchenTickets(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, ICurrentUser currentUser, IClock clock, KitchenSync sync)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _currentUser = currentUser;
        _clock = clock;
        _sync = sync;
    }

    public IQueryable<KitchenOrder> Tickets() =>
        _db.KitchenOrders.AsNoTracking()
            .Include(k => k.Order).ThenInclude(o => o!.Table)
            .Include(k => k.Items).ThenInclude(i => i.OrderItem).ThenInclude(oi => oi!.Modifiers);

    public async Task<Result<KitchenTicketDto>> GetAsync(int id, CancellationToken cancellationToken)
    {
        var ticket = await Tickets().FirstOrDefaultAsync(k => k.Id == id, cancellationToken);
        return ticket is null ? AppErrors.NotFound("Ticket", id) : (await ToDtosAsync(new[] { ticket }, cancellationToken))[0];
    }

    // Phase 49 / KIT-006: one CANCEL / AMEND slip row as the ticket DTO and the amendments read both show it (needs KitchenVoidTicket loaded).
    internal static KitchenAmendmentDto ToAmendmentDto(KitchenOrderAmendment a) => new()
    {
        Id = a.Id,
        VoidTicketId = a.KitchenVoidTicketId,
        SlipNumber = a.KitchenVoidTicket?.SlipNumber ?? string.Empty,
        KitchenOrderId = a.KitchenOrderId,
        OrderItemId = a.OrderItemId,
        Kind = a.Kind,
        ItemName = a.ItemName,
        OldQuantity = a.OldQuantity,
        NewQuantity = a.NewQuantity,
        OldNote = a.OldNote,
        NewNote = a.NewNote,
        Reason = a.Reason,
        WasteRecorded = a.WasteRecorded,
        CreatedAtUtc = a.CreatedAt,
    };

    public async Task<Result<List<KitchenAmendmentDto>>> GetAmendmentsAsync(int ticketId, CancellationToken cancellationToken)
    {
        if (!await _db.KitchenOrders.AsNoTracking().AnyAsync(k => k.Id == ticketId, cancellationToken))
        {
            return AppErrors.NotFound("Ticket", ticketId);
        }

        var rows = await _db.KitchenOrderAmendments.AsNoTracking().Include(a => a.KitchenVoidTicket)
            .Where(a => a.KitchenOrderId == ticketId).OrderBy(a => a.Id).ToListAsync(cancellationToken);
        return rows.Select(ToAmendmentDto).ToList();
    }

    public async Task<List<KitchenTicketDto>> ToDtosAsync(IReadOnlyCollection<KitchenOrder> tickets, CancellationToken cancellationToken)
    {
        var waiterIds = tickets.Select(t => t.Order!.WaiterId).Distinct().ToList();
        var waiters = await _db.Users.AsNoTracking().Where(u => waiterIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        var stations = await _db.PreparationStations.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Code, cancellationToken);
        // One batched lookup for every item on the page (a fixed number of queries however many items there are).
        var menuItemIds = tickets.SelectMany(t => t.Items).Select(i => i.OrderItem!.MenuItemId).Distinct().ToList();
        var images = await _db.MenuItems.AsNoTracking()
            .Where(m => menuItemIds.Contains(m.Id) && m.ImagePath != null)
            .Select(m => new { m.Id, m.ImagePath })
            .ToDictionaryAsync(m => m.Id, m => MenuImageRoutes.UrlFor(m.ImagePath!), cancellationToken);
        var orderIds = tickets.Select(t => t.OrderId).Distinct().ToList();
        var orderChairs = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && orderIds.Contains(oc.OrderId))
            .Select(oc => new { oc.OrderId, oc.Chair!.Number })
            .ToListAsync(cancellationToken);
        var chairLookup = orderChairs
            .GroupBy(x => x.OrderId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.Select(x => x.Number).Distinct().OrderBy(n => n).ToList());
        var delayMinutes = await _db.IntSettingAsync(SettingKeys.KitchenDelayMinutes, 15, cancellationToken);
        var ticketIds = tickets.Select(t => t.Id).ToList();
        var amendmentCounts = await _db.KitchenVoidTickets.AsNoTracking()
            .Where(v => ticketIds.Contains(v.KitchenOrderId))
            .GroupBy(v => v.KitchenOrderId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        // Phase 49: amendment history and who completed the ticket, in two batched lookups (only for tickets that have any).
        var amended = amendmentCounts.Keys.ToList();
        var amendmentRows = amended.Count == 0
            ? new List<KitchenOrderAmendment>()
            : await _db.KitchenOrderAmendments.AsNoTracking().Include(a => a.KitchenVoidTicket)
                .Where(a => amended.Contains(a.KitchenOrderId)).OrderBy(a => a.Id).ToListAsync(cancellationToken);
        var amendmentsByTicket = amendmentRows.GroupBy(a => a.KitchenOrderId).ToDictionary(g => g.Key, g => (IReadOnlyList<KitchenAmendmentDto>)g.Select(ToAmendmentDto).ToList());        var completerIds = tickets.Where(t => t.CompletedBy != null).Select(t => t.CompletedBy!.Value).Distinct().ToList();
        var completers = completerIds.Count == 0
            ? new Dictionary<int, string>()
            : await _db.Users.AsNoTracking().Where(u => completerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        // Client UAT 2026-12-10: lines ordered before serving chairs existed name their chair from ChairId.
        var legacyServing = await HotelPOS.Application.Features.Floor.ServingChairs.LegacyLabelsAsync(_db, tickets.SelectMany(t => t.Items).Select(i => i.OrderItem), cancellationToken);
        var now = _clock.UtcNow;
        return tickets.Select(t => ToDto(
            t,
            waiters.GetValueOrDefault(t.Order!.WaiterId, string.Empty),
            stations.GetValueOrDefault(t.PreparationStationId, string.Empty),
            images,
            chairLookup.GetValueOrDefault(t.OrderId, Array.Empty<int>()),
            now,
            delayMinutes,
            amendmentCounts.GetValueOrDefault(t.Id),
            amendmentsByTicket.GetValueOrDefault(t.Id) ?? Array.Empty<KitchenAmendmentDto>(),
            t.CompletedBy is { } cb ? completers.GetValueOrDefault(cb) : null,
            legacyServing)).ToList();
    }

    // One step of the ticket state machine; the order and table follow the tickets. guard runs first and may refuse (403);
    // audit adds fields to the audit entry; afterCommit publishes extra events once the change is saved.
    public Task<Result<KitchenTicketDto>> ChangeAsync(
        int id,
        string auditAction,
        Action<KitchenOrder, int, DateTime> change,
        CancellationToken cancellationToken,
        Func<KitchenOrder, AppError?>? guard = null,
        Func<KitchenOrder, object?>? audit = null,
        Func<KitchenOrder, Task>? afterCommit = null) =>
        ChangeCoreAsync(id, auditAction, alreadyAtTarget: null, change, cancellationToken, guard, audit, afterCommit);

    // Same transition with retry/double-tap idempotency when the ticket is already at its target status.
    public Task<Result<KitchenTicketDto>> ChangeIdempotentAsync(
        int id,
        string auditAction,
        Func<KitchenOrderStatus, bool> alreadyAtTarget,
        Action<KitchenOrder, int, DateTime> change,
        CancellationToken cancellationToken,
        Func<KitchenOrder, AppError?>? guard = null,
        Func<KitchenOrder, object?>? audit = null,
        Func<KitchenOrder, Task>? afterCommit = null) =>
        ChangeCoreAsync(id, auditAction, alreadyAtTarget, change, cancellationToken, guard, audit, afterCommit);

    private async Task<Result<KitchenTicketDto>> ChangeCoreAsync(
        int id,
        string auditAction,
        Func<KitchenOrderStatus, bool>? alreadyAtTarget,
        Action<KitchenOrder, int, DateTime> change,
        CancellationToken cancellationToken,
        Func<KitchenOrder, AppError?>? guard,
        Func<KitchenOrder, object?>? audit,
        Func<KitchenOrder, Task>? afterCommit)
    {
        // Lock the order before it is read (UAT 2026-12-09 scenario I): a payment of the same order waits, or is waited for, so the
        // last ticket leaving the pass and the payment never both miss closing a Paid order.
        if (await _db.KitchenOrders.Where(k => k.Id == id).Select(k => (int?)k.OrderId).FirstOrDefaultAsync(cancellationToken) is { } lockOrderId)
        {
            await _db.LockOrderAsync(lockOrderId, cancellationToken);
        }

        var ticket = await _db.KitchenOrders
            .Include(k => k.Order).ThenInclude(o => o!.Table)
            .FirstOrDefaultAsync(k => k.Id == id, cancellationToken);
        if (ticket is null)
        {
            return AppErrors.NotFound("Ticket", id);
        }

        if (guard?.Invoke(ticket) is { } refused)
        {
            return refused;
        }

        if (alreadyAtTarget is not null && alreadyAtTarget(ticket.Status))
        {
            return await GetAsync(id, cancellationToken);
        }

        var wasReady = ticket.Status == KitchenOrderStatus.Ready;
        try
        {
            change(ticket, _currentUser.UserId ?? 0, _clock.UtcNow);
        }
        catch (DomainException ex)
        {
            return AppErrors.InvalidState(ex.Message, (await GetAsync(id, cancellationToken)).Value);
        }

        var order = ticket.Order!;
        var table = order.Table!;
        var tickets = await _sync.LoadTicketsAsync(order.Id, cancellationToken);
        var kitchenChange = await _sync.RecomputeAsync(order, tickets, table, cancellationToken, await _sync.AutoCloseEnabledAsync(cancellationToken));
        _audit.Add(auditAction, "KitchenTicket", ticket.Id.ToString(CultureInfo.InvariantCulture),
            newValues: audit?.Invoke(ticket) ?? new { ticket.TicketNumber, ticket.Status, Order = order.OrderNumber });

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AppErrors.Concurrency("ticket", (await GetAsync(id, cancellationToken)).Value);
        }

        var newlyReady = !wasReady && ticket.Status == KitchenOrderStatus.Ready ? new[] { ticket.TicketNumber } : Array.Empty<string>();
        var readyOrigin = newlyReady.Length > 0 ? await ReadyOriginAsync(ticket, order, cancellationToken) : null;
        _afterCommit.Enqueue(() => _sync.PublishAsync(order, table, kitchenChange, Array.Empty<KitchenOrder>(), new[] { ticket }, newlyReady, readyOrigin));
        if (afterCommit is not null)
        {
            _afterCommit.Enqueue(() => afterCommit(ticket));
        }

        return await GetAsync(id, cancellationToken);
    }

    // Owner decision 2026-12-05 (counter combine): the waiter of the order a ticket was combined out of, or null for a ticket that never moved.
    public Task<int?> OriginWaiterIdAsync(int ticketId, CancellationToken cancellationToken) =>
        _db.KitchenOrders.AsNoTracking()
            .Where(k => k.Id == ticketId && k.MergedFromOrderId != null)
            .Select(k => _db.Orders.Where(o => o.Id == k.MergedFromOrderId).Select(o => (int?)o.WaiterId).FirstOrDefault())
            .FirstOrDefaultAsync(cancellationToken);

    // A moved ticket that turns Ready is announced to the waiter and table it was ordered for (its frozen KOT header), not to the
    // order it was combined into: the guests did not move, so the food goes to their table.
    private async Task<ReadyOrigin?> ReadyOriginAsync(KitchenOrder ticket, HotelPOS.Domain.Orders.Order order, CancellationToken cancellationToken)
    {
        if (ticket.MergedFromOrderId is not { } fromId)
        {
            return null;
        }

        var source = await _db.Orders.AsNoTracking().Where(o => o.Id == fromId).Select(o => new { o.WaiterId, o.TableId }).FirstOrDefaultAsync(cancellationToken);
        if (source is null || (source.WaiterId == order.WaiterId && source.TableId == order.TableId))
        {
            return null;
        }

        return new ReadyOrigin(source.WaiterId, source.TableId, string.IsNullOrWhiteSpace(ticket.TableLabelAtCreate) ? null : ticket.TableLabelAtCreate);
    }

    // The seat the dish is for goes first on every ticket view ("Seat 4A · no onion").
    internal static string? SeatNotes(string? seatCode, string? notes)
    {
        if (string.IsNullOrWhiteSpace(seatCode))
        {
            return notes;
        }

        return string.IsNullOrWhiteSpace(notes) ? $"Seat {seatCode}" : $"Seat {seatCode} · {notes}";
    }

    private static KitchenTicketDto ToDto(
        KitchenOrder ticket,
        string liveWaiterName,
        string stationCode,
        IReadOnlyDictionary<int, string> images,
        IReadOnlyList<int> liveChairNumbers,
        DateTime nowUtc,
        int delayMinutes,
        int amendmentCount,
        IReadOnlyList<KitchenAmendmentDto> amendments,
        string? completedByName,
        IReadOnlyDictionary<int, string> legacyServing)
    {
        var liveTableCode = ticket.Order is null
            ? string.Empty
            : OrderChannels.TableLabel(ticket.Order.OrderType, ticket.Order.OrderNumber, ticket.Order.Table?.Code);
        // KIT-010: the header the ticket was created with; rows from before Phase 8 use the live values.
        var tableCode = string.IsNullOrWhiteSpace(ticket.TableLabelAtCreate) ? liveTableCode : ticket.TableLabelAtCreate;
        var waiterName = string.IsNullOrWhiteSpace(ticket.WaiterNameAtCreate) ? liveWaiterName : ticket.WaiterNameAtCreate;
        var chairNumbers = ticket.ChairsLabelAtCreate is null
            ? liveChairNumbers
            : HotelPOS.Contracts.Floor.SeatingLabel.ParseChairsCsv(ticket.ChairsLabelAtCreate);
        // Client UAT 2026-12-09 (merged tables): chairs of joined tables, named by table on the KDS header too.
        var byTable = ticket.ChairsLabelAtCreate?.Contains(':') == true
            ? HotelPOS.Contracts.Floor.SeatingLabel.Create(tableCode, null, HotelPOS.Contracts.Floor.SeatingLabel.ParseChairRefs(ticket.ChairsLabelAtCreate, tableCode))
            : null;
        var isLiveCook = ticket.Status is KitchenOrderStatus.New or KitchenOrderStatus.Accepted or KitchenOrderStatus.Preparing;
        // Client UAT 2026-12-10: the ticket's serving destination comes from its own dishes; the party's chairs are context only.
        var dineIn = (ticket.Order?.OrderType ?? OrderType.DineIn) == OrderType.DineIn;
        var servingLabel = dineIn
            ? HotelPOS.Contracts.Floor.SeatingLabel.TicketServingLabel(
                ticket.Items.Where(i => !i.IsCancelled).Select(i => HotelPOS.Application.Features.Floor.ServingChairs.LabelOf(i.OrderItem, legacyServing)),
                chairNumbers.Count > 0)
            : null;
        return new()
        {
            Id = ticket.Id,
            TicketNumber = ticket.TicketNumber,
            OrderId = ticket.OrderId,
            OrderNumber = ticket.Order?.OrderNumber ?? 0,
            BatchNumber = ticket.BatchNumber,
            TableCode = tableCode,
            OrderType = ticket.Order?.OrderType ?? OrderType.DineIn,
            CustomerName = ticket.Order?.CustomerName,
            CustomerPhone = ticket.Order?.CustomerPhone,
            DeliveryAddress = ticket.Order?.DeliveryAddress,
            OrderNotes = string.IsNullOrWhiteSpace(ticket.Order?.Notes) ? null : ticket.Order!.Notes,
            WaiterName = waiterName,
            StationId = ticket.PreparationStationId,
            StationCode = stationCode,
            SeatCode = ticket.SeatCode,
            ChairNumbers = chairNumbers,
            KotHeader = ticket.Order is null ? null : byTable is { SpansTables: true } ? byTable.FormatKotHeader(ticket.Order.OrderType, ticket.Order.OrderNumber, waiterName, servingLabel: servingLabel) : HotelPOS.Application.Features.Print.PrintDocuments.FormatKotHeader(tableCode, chairNumbers, ticket.Order.OrderNumber, waiterName, servingLabel),
            ServingLabel = servingLabel,
            NowAtTableCode = string.Equals(tableCode, liveTableCode, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(liveTableCode) ? null : liveTableCode,
            BillLetter = ticket.Order?.BillLetter,
            ChairsLabel = byTable is { SpansTables: true } ? byTable.ChairsCommaSpace : chairNumbers.Count > 0 ? string.Join(",", chairNumbers) : null,
            PrepSeconds = ticket.StartedAt is { } started && ticket.ReadyAt is { } readyAt ? (int)Math.Max(0, (readyAt - started).TotalSeconds) : null,
            IsDelayed = delayMinutes > 0 && isLiveCook && (nowUtc - ticket.CreatedAt).TotalMinutes >= delayMinutes,
            AmendmentCount = amendmentCount,
            Amendments = amendments,
            CompletedByName = completedByName,
            CollectedBy = ticket.CollectedBy,
            RecallCount = ticket.RecallCount,
            LastRecallReason = ticket.LastRecallReason,
            Status = ticket.Status,
        CreatedAtUtc = ticket.CreatedAt,
        AcceptedAtUtc = ticket.AcceptedAt,
        StartedAtUtc = ticket.StartedAt,
        ReadyAtUtc = ticket.ReadyAt,
        CompletedAtUtc = ticket.CompletedAt,
        PickupKind = ticket.PickupKind,
        CancelledAtUtc = ticket.CancelledAt,
        Items = ticket.Items.OrderBy(i => i.Id).Select(i => new KitchenTicketItemDto
        {
            OrderItemId = i.OrderItemId,
            Name = i.OrderItem?.DisplayName ?? string.Empty,
            PortionName = i.OrderItem?.PortionName,
            PortionQuantity = i.OrderItem?.PortionQuantity,
            PortionUnit = i.OrderItem?.PortionUnit,
            Quantity = i.Quantity,
            Notes = SeatNotes(i.OrderItem?.SeatCode, i.OrderItem?.Notes),
            Modifiers = i.OrderItem?.Modifiers.Select(m => m.Name).ToList() ?? new List<string>(),
            IsCancelled = i.IsCancelled,
            IsParcel = i.OrderItem?.IsParcel ?? false,
            SeatCode = i.OrderItem?.SeatCode,
            ServingTableCode = i.OrderItem?.ServingTableCode,
            ServingLabel = dineIn ? HotelPOS.Application.Features.Floor.ServingChairs.LabelOf(i.OrderItem, legacyServing) : null,
            ImageUrl = i.OrderItem is not null && images.TryGetValue(i.OrderItem.MenuItemId, out var url) ? url : null,
        }).ToList(),
        RowVersion = RowVersions.Encode(ticket.RowVersion),
    };
    }
}
