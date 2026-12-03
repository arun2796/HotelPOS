using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Print;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Print.Queries;

// PRN-001: what a kitchen terminal that prints KOTs automatically has missed (it was offline, restarting, or the SignalR event
// was lost): open tickets and CANCEL / AMEND slips of the station with no printed copy and no copy in flight. The terminal
// calls it on start, on reconnect and every minute, then reserves each with AutoPrint=true (the claim stops a second terminal
// printing the same one). Only the last PendingWindowHours are looked at, so a terminal switched on next morning does not
// print yesterday's paper.
public sealed record GetPendingKotsQuery(int? StationId, DateTime? SinceUtc) : IQuery<IReadOnlyList<PendingKotDto>>, IRequirePermission
{
    public string Permission => Permissions.KitchenView;
}

internal sealed class GetPendingKotsHandler : IQueryHandler<GetPendingKotsQuery, IReadOnlyList<PendingKotDto>>
{
    private const int PendingWindowHours = 6;
    private const int MaxRows = 100;

    private readonly IAppDbContext _db;
    private readonly IClock _clock;

    public GetPendingKotsHandler(IAppDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<IReadOnlyList<PendingKotDto>>> Handle(GetPendingKotsQuery request, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var floor = now.AddHours(-PendingWindowHours);
        var since = request.SinceUtc is { } s && s > floor ? s : floor;
        var inFlightSince = now - PrintLog.InFlightWindow;
        var logs = _db.PrintLogs.AsNoTracking();

        var tickets = await _db.KitchenOrders.AsNoTracking()
            .Where(k => k.CreatedAt >= since
                && (k.Status == KitchenOrderStatus.New || k.Status == KitchenOrderStatus.Accepted || k.Status == KitchenOrderStatus.Preparing)
                && (request.StationId == null || k.PreparationStationId == request.StationId)
                && !logs.Any(p => p.DocumentType == PrintDocumentType.Kot && p.DocumentId == k.Id
                    && (p.Result == PrintResult.Printed || (p.Result == PrintResult.Reserved && p.CreatedAt >= inFlightSince))))
            .OrderBy(k => k.CreatedAt)
            .Take(MaxRows)
            .Select(k => new PendingKotDto
            {
                DocumentType = PrintDocumentType.Kot,
                DocumentId = k.Id,
                TicketId = k.Id,
                Number = k.TicketNumber,
                StationId = k.PreparationStationId,
                CreatedAtUtc = k.CreatedAt,
            })
            .ToListAsync(cancellationToken);

        var slips = await _db.KitchenVoidTickets.AsNoTracking()
            .Where(v => v.CreatedAt >= since
                && (request.StationId == null || v.PreparationStationId == request.StationId)
                && !logs.Any(p => p.DocumentType == PrintDocumentType.KotAmendment && p.DocumentId == v.Id
                    && (p.Result == PrintResult.Printed || (p.Result == PrintResult.Reserved && p.CreatedAt >= inFlightSince))))
            .OrderBy(v => v.CreatedAt)
            .Take(MaxRows)
            .Select(v => new PendingKotDto
            {
                DocumentType = PrintDocumentType.KotAmendment,
                DocumentId = v.Id,
                TicketId = v.KitchenOrderId,
                Number = v.SlipNumber,
                StationId = v.PreparationStationId,
                CreatedAtUtc = v.CreatedAt,
            })
            .ToListAsync(cancellationToken);

        IReadOnlyList<PendingKotDto> all = tickets.Concat(slips).OrderBy(p => p.CreatedAtUtc).ToList();
        return Result<IReadOnlyList<PendingKotDto>>.Ok(all);
    }
}
