using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Print;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Print.Queries;

// PRN-007: the printed copies a terminal has not confirmed (the terminal reported a failure, or never answered), read from the
// server's print log so they survive an app restart. Scope: the caller's own terminal; a manager may name another terminal or ask
// for all of them. A copy is dropped once a later copy of the same document printed fine. Every signed-in role prints something, so
// there is no permission; the scope is the rule.
public sealed record GetPrintFailuresQuery(Guid? DeviceId, bool AllDevices) : IQuery<IReadOnlyList<PrintFailureDto>>;

internal sealed class GetPrintFailuresHandler : IQueryHandler<GetPrintFailuresQuery, IReadOnlyList<PrintFailureDto>>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly PrintLog _log;

    public GetPrintFailuresHandler(IAppDbContext db, ICurrentUser currentUser, IClock clock, PrintLog log)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _log = log;
    }

    public async Task<Result<IReadOnlyList<PrintFailureDto>>> Handle(GetPrintFailuresQuery request, CancellationToken cancellationToken)
    {
        var isManager = HotelPOS.Application.Features.Security.StaffScope.IsPrintSupervisor(_currentUser);
        if ((request.AllDevices || (request.DeviceId is { } other && other != _currentUser.DeviceId)) && !isManager)
        {
            return AppErrors.Forbidden("Only a manager can see the failed prints of other terminals.");
        }

        var now = _clock.UtcNow;
        var since = now.AddDays(-PrintFailures.LookBackDays);
        var unconfirmedBefore = now.AddMinutes(-PrintFailures.UnconfirmedAfterMinutes);
        var logs = _db.PrintLogs.AsNoTracking();
        var scoped = logs.Where(p => p.Output == PrintOutput.Printer && p.CreatedAt >= since);
        if (!request.AllDevices)
        {
            var device = request.DeviceId ?? _currentUser.DeviceId;
            scoped = device is { } id ? scoped.Where(p => p.DeviceId == id) : scoped.Where(p => p.UserId == _currentUser.UserId);
        }

        var entries = await scoped
            .Where(p => p.Result == PrintResult.Failed || (p.Result == PrintResult.Reserved && p.CreatedAt < unconfirmedBefore))
            .Where(p => !logs.Any(q => q.DocumentType == p.DocumentType && q.DocumentId == p.DocumentId
                && q.CopyNumber > p.CopyNumber && q.Result == PrintResult.Printed))
            .OrderByDescending(p => p.CreatedAt)
            .Take(PrintFailures.MaxRows)
            .ToListAsync(cancellationToken);

        var deviceIds = entries.Select(e => e.DeviceId).OfType<Guid>().Distinct().ToList();
        var devices = await _db.Devices.AsNoTracking().Where(d => deviceIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        var rows = new List<PrintFailureDto>(entries.Count);
        foreach (var entry in entries)
        {
            rows.Add(new PrintFailureDto
            {
                PrintLogId = entry.Id,
                DocumentType = entry.DocumentType,
                DocumentId = entry.DocumentId,
                DocumentNumber = await _log.DocumentNumberAsync(entry.DocumentType, entry.DocumentId, cancellationToken),
                CopyNumber = entry.CopyNumber,
                PrinterName = entry.PrinterName,
                DeviceName = entry.DeviceId is { } d ? devices.GetValueOrDefault(d) : null,
                CreatedAtUtc = entry.CreatedAt,
                Result = entry.Result,
                Error = entry.Result == PrintResult.Failed ? entry.Error : "The terminal never confirmed that this copy came out.",
            });
        }

        return Result<IReadOnlyList<PrintFailureDto>>.Ok(rows);
    }
}
