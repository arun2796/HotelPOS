using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Reservations.Commands;

public sealed record ListWaitlistQuery : IQuery<IReadOnlyList<WaitlistEntryDto>>, IRequirePermission
{
    public string Permission => Permissions.ReservationsView;
}

internal sealed class ListWaitlistHandler : IQueryHandler<ListWaitlistQuery, IReadOnlyList<WaitlistEntryDto>>
{
    private readonly IAppDbContext _db;

    public ListWaitlistHandler(IAppDbContext db)
    {
        _db = db;
    }

    public async Task<Result<IReadOnlyList<WaitlistEntryDto>>> Handle(ListWaitlistQuery request, CancellationToken cancellationToken)
    {
        var rows = await _db.WaitlistEntries.AsNoTracking()
            .Where(w => w.IsWaiting)
            .OrderBy(w => w.CreatedAt)
            .Select(w => new WaitlistEntryDto
            {
                Id = w.Id,
                CustomerName = w.CustomerName,
                CustomerPhone = w.CustomerPhone,
                GuestCount = w.GuestCount,
                Notes = w.Notes,
                IsWaiting = w.IsWaiting,
                AssignedTableId = w.AssignedTableId,
                CreatedAtUtc = w.CreatedAt,
            })
            .ToListAsync(cancellationToken);

        return rows;
    }
}

public sealed record AddToWaitlistCommand(CreateWaitlistRequest Input)
    : ICommand<WaitlistEntryDto>, IHasInput<CreateWaitlistRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.ReservationsManage;
}

public sealed class CreateWaitlistRequestValidator : AbstractValidator<CreateWaitlistRequest>
{
    public CreateWaitlistRequestValidator()
    {
        RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(ReservationLimits.CustomerNameMaxLength);
        RuleFor(x => x.CustomerPhone).NotEmpty().MaximumLength(ReservationLimits.CustomerPhoneMaxLength);
        RuleFor(x => x.GuestCount).InclusiveBetween(ReservationLimits.MinPartySize, ReservationLimits.MaxPartySize);
        RuleFor(x => x.Notes).MaximumLength(ReservationLimits.NotesMaxLength);
    }
}

internal sealed class AddToWaitlistHandler : ICommandHandler<AddToWaitlistCommand, WaitlistEntryDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;

    public AddToWaitlistHandler(IAppDbContext db, IClock clock, IAuditTrail audit)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    public async Task<Result<WaitlistEntryDto>> Handle(AddToWaitlistCommand command, CancellationToken cancellationToken)
    {
        var req = command.Input;
        WaitlistEntry entry;
        try
        {
            entry = new WaitlistEntry(req.CustomerName, req.CustomerPhone, req.GuestCount, req.Notes, _clock.UtcNow);
        }
        catch (DomainException ex)
        {
            return AppErrors.Validation("waitlist", ex.Message);
        }

        _db.WaitlistEntries.Add(entry);
        await _db.SaveChangesAsync(cancellationToken);

        _audit.Add(AuditActions.WaitlistAdded, nameof(WaitlistEntry), entry.Id.ToString(),
            newValues: new { entry.CustomerName, entry.GuestCount });

        return ToDto(entry);
    }

    internal static WaitlistEntryDto ToDto(WaitlistEntry w) => new()
    {
        Id = w.Id,
        CustomerName = w.CustomerName,
        CustomerPhone = w.CustomerPhone,
        GuestCount = w.GuestCount,
        Notes = w.Notes,
        IsWaiting = w.IsWaiting,
        AssignedTableId = w.AssignedTableId,
        CreatedAtUtc = w.CreatedAt,
    };
}

public sealed record SeatWaitlistEntryCommand(int Id, SeatWaitlistRequest Input)
    : ICommand<WaitlistEntryDto>, IHasInput<SeatWaitlistRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.ReservationsManage;
}

public sealed class SeatWaitlistRequestValidator : AbstractValidator<SeatWaitlistRequest>
{
    public SeatWaitlistRequestValidator()
    {
        RuleFor(x => x.TableId).GreaterThan(0);
    }
}

internal sealed class SeatWaitlistEntryHandler : ICommandHandler<SeatWaitlistEntryCommand, WaitlistEntryDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;
    private readonly MediatR.ISender _sender;

    public SeatWaitlistEntryHandler(IAppDbContext db, IClock clock, IAuditTrail audit, MediatR.ISender sender)
    {
        _sender = sender;
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    public async Task<Result<WaitlistEntryDto>> Handle(SeatWaitlistEntryCommand command, CancellationToken cancellationToken)
    {
        var entry = await _db.WaitlistEntries.FirstOrDefaultAsync(w => w.Id == command.Id, cancellationToken);
        if (entry is null)
        {
            return AppErrors.NotFound("WaitlistEntry", command.Id);
        }

        var table = await _db.Tables.AsNoTracking().FirstOrDefaultAsync(t => t.Id == command.Input.TableId && t.IsActive, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", command.Input.TableId);
        }

        // Seating is real (FLR-019): the party takes guest-count chairs of an available table through the single seating path,
        // which also marks the entry seated, instead of only writing a table id on the entry.
        var seated = await _sender.Send(new HotelPOS.Application.Features.Floor.Commands.SeatPartyCommand(table.Id, new HotelPOS.Contracts.Floor.SeatPartyRequest
        {
            GuestCount = entry.GuestCount,
            WaitlistEntryId = entry.Id,
            Notes = entry.Notes,
        }), cancellationToken);
        if (seated.IsFailure)
        {
            return seated.Error!;
        }

        _audit.Add(AuditActions.WaitlistSeated, nameof(WaitlistEntry), entry.Id.ToString(),
            newValues: new { entry.CustomerName, Table = table.Code });
        await _db.SaveChangesAsync(cancellationToken);

        return AddToWaitlistHandler.ToDto(entry);
    }
}

public sealed record CancelWaitlistEntryCommand(int Id)
    : ICommand<WaitlistEntryDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.ReservationsManage;
}

internal sealed class CancelWaitlistEntryHandler : ICommandHandler<CancelWaitlistEntryCommand, WaitlistEntryDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;

    public CancelWaitlistEntryHandler(IAppDbContext db, IClock clock, IAuditTrail audit)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
    }

    public async Task<Result<WaitlistEntryDto>> Handle(CancelWaitlistEntryCommand command, CancellationToken cancellationToken)
    {
        var entry = await _db.WaitlistEntries.FirstOrDefaultAsync(w => w.Id == command.Id, cancellationToken);
        if (entry is null)
        {
            return AppErrors.NotFound("WaitlistEntry", command.Id);
        }

        try
        {
            entry.Cancel(_clock.UtcNow);
        }
        catch (DomainException ex)
        {
            return AppErrors.InvalidState(ex.Message);
        }

        _audit.Add(AuditActions.WaitlistCancelled, nameof(WaitlistEntry), entry.Id.ToString(),
            newValues: new { entry.CustomerName });
        await _db.SaveChangesAsync(cancellationToken);

        return AddToWaitlistHandler.ToDto(entry);
    }
}

public sealed record ProcessOverdueReservationsCommand : ICommand<int>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.ReservationsManage;
}

internal sealed class ProcessOverdueReservationsHandler : ICommandHandler<ProcessOverdueReservationsCommand, int>
{
    private readonly ChairReservationSync _sync;

    public ProcessOverdueReservationsHandler(ChairReservationSync sync)
    {
        _sync = sync;
    }

    public async Task<Result<int>> Handle(ProcessOverdueReservationsCommand command, CancellationToken cancellationToken) =>
        await _sync.ProcessOverdueReservationsAsync(cancellationToken);
}

// Promotion (FLR-019 follow-up): a table or some of its chairs became free, so the party that has waited longest and fits the free chairs
// is seated there through the one seating path. Nobody is skipped for a smaller party unless the first in line does not fit.
public sealed record PromoteWaitlistCommand(int TableId)
    : ICommand<WaitlistEntryDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.ReservationsManage;
}

internal sealed class PromoteWaitlistHandler : ICommandHandler<PromoteWaitlistCommand, WaitlistEntryDto>
{
    private readonly IAppDbContext _db;
    private readonly MediatR.ISender _sender;

    public PromoteWaitlistHandler(IAppDbContext db, MediatR.ISender sender)
    {
        _db = db;
        _sender = sender;
    }

    public async Task<Result<WaitlistEntryDto>> Handle(PromoteWaitlistCommand command, CancellationToken cancellationToken)
    {
        var table = await _db.Tables.AsNoTracking().Include(t => t.Chairs)
            .FirstOrDefaultAsync(t => t.Id == command.TableId && t.IsActive, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", command.TableId);
        }

        var free = table.Chairs.Count(c => c.IsActive && c.Status == ChairStatus.Free);
        var next = (await _db.WaitlistEntries.AsNoTracking()
                .Where(w => w.IsWaiting)
                .OrderBy(w => w.CreatedAt)
                .ToListAsync(cancellationToken))
            .FirstOrDefault(w => w.GuestCount <= free);
        if (next is null)
        {
            return AppErrors.BusinessRule($"No waiting party fits the {free} free chair{(free == 1 ? string.Empty : "s")} of table {table.Code}.");
        }

        return await _sender.Send(new SeatWaitlistEntryCommand(next.Id, new SeatWaitlistRequest { TableId = table.Id }), cancellationToken);
    }
}
