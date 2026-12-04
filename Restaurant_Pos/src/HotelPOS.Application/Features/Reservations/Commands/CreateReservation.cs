using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Floor;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Reservations.Commands;

public sealed record CreateReservationCommand(CreateReservationRequest Input)
    : ICommand<ReservationDto>, IHasInput<CreateReservationRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.ReservationsManage;
}

public sealed class CreateReservationRequestValidator : AbstractValidator<CreateReservationRequest>
{
    public CreateReservationRequestValidator()
    {
        RuleFor(x => x.TableId).GreaterThan(0).WithMessage("Select a table.");
        RuleFor(x => x.CustomerName)
            .NotEmpty().WithMessage("Customer name is required.")
            .MaximumLength(ReservationLimits.CustomerNameMaxLength);
        RuleFor(x => x.CustomerPhone)
            .NotEmpty().WithMessage("Customer phone is required.")
            .MaximumLength(ReservationLimits.CustomerPhoneMaxLength)
            .Matches(@"^[+]?[0-9][0-9 ()-]{5,}$").WithMessage("Enter a valid phone number (digits, spaces, + - and brackets).");
        RuleFor(x => x.PartySize)
            .InclusiveBetween(ReservationLimits.MinPartySize, ReservationLimits.MaxPartySize);
        RuleFor(x => x.Notes)
            .MaximumLength(ReservationLimits.NotesMaxLength);
        RuleFor(x => x.EndTimeUtc)
            .GreaterThan(x => x.StartTimeUtc).WithMessage("Reservation end time must be after start time.");
    }
}

internal sealed class CreateReservationHandler : ICommandHandler<CreateReservationCommand, ReservationDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly ReservationEvents _events;
    private readonly ChairReservationSync _chairSync;

    public CreateReservationHandler(
        IAppDbContext db,
        IClock clock,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        ReservationEvents events,
        ChairReservationSync chairSync)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
        _afterCommit = afterCommit;
        _events = events;
        _chairSync = chairSync;
    }

    public async Task<Result<ReservationDto>> Handle(CreateReservationCommand command, CancellationToken cancellationToken)
    {
        var input = command.Input;
        var table = await _db.Tables.Include(t => t.Section).Include(t => t.Chairs)
            .FirstOrDefaultAsync(t => t.Id == input.TableId, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", input.TableId);
        }

        if (!table.IsActive)
        {
            return AppErrors.BusinessRule($"Table {table.Code} is inactive and cannot accept reservations.");
        }

        // An hour's grace (a late booking for a guest already at the door); a start time hours ago is a mistake.
        if (input.StartTimeUtc < _clock.UtcNow.AddHours(-1))
        {
            return AppErrors.Validation("startTimeUtc", "The reservation cannot start in the past.");
        }

        if (input.ChairNumbers.Count > 0)
        {
            var validNums = table.Chairs.Select(c => c.Number).ToHashSet();
            var invalid = input.ChairNumbers.FirstOrDefault(n => !validNums.Contains(n));
            if (invalid != 0)
            {
                return AppErrors.Validation("chairNumbers", $"Table {table.Code} does not have chair {invalid}.");
            }
        }

        if (ReservationChairRows.CapacityError(table, input.PartySize, input.ChairNumbers) is { } tooBig)
        {
            return tooBig;
        }

        if (await ReservationChairRows.ClashAsync(_db, table, input.ChairNumbers, input.StartTimeUtc, input.EndTimeUtc, null, cancellationToken) is { } clash)
        {
            return clash;
        }

        if (await ReservationOverlap.HasOverlapAsync(_db, table.Id, input.StartTimeUtc, input.EndTimeUtc, input.ChairNumbers, ct: cancellationToken))
        {
            return AppErrors.Duplicate($"Table {table.Code} is already booked during this time slot.");
        }

        var reservation = new Reservation(
            table.Id,
            input.CustomerName,
            input.CustomerPhone,
            input.PartySize,
            input.StartTimeUtc,
            input.EndTimeUtc,
            input.Notes,
            _clock.UtcNow,
            input.ChairNumbers);

        _db.Reservations.Add(reservation);
        await _chairSync.ReserveChairsIfActiveWindowAsync(table, reservation, cancellationToken);
        await ReservationChairRows.SyncAsync(_db, reservation, table, cancellationToken);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ReservationChairRows.IsExclusionViolation(ex))
        {
            // Two bookings of the same chair raced: the other one committed first.
            _db.ChangeTracker.Clear();
            return await ReservationChairRows.ClashAsync(_db, table, input.ChairNumbers, input.StartTimeUtc, input.EndTimeUtc, null, cancellationToken)
                ?? AppErrors.Duplicate($"Table {table.Code} is already booked during this time slot.");
        }
        catch (Exception ex) when (ReservationChairRows.IsDeadlock(ex))
        {
            // The other booking won the race and the database rolled this one back: the same answer as a lost race.
            _db.ChangeTracker.Clear();
            return AppErrors.Duplicate($"Table {table.Code} is already booked during this time slot.");
        }

        _audit.Add(AuditActions.ReservationCreated, nameof(Reservation), reservation.Id.ToString(), null,
            new { Table = table.Code, reservation.CustomerName, reservation.CustomerPhone, reservation.PartySize, reservation.StartTimeUtc, reservation.EndTimeUtc, reservation.ChairNumbersCsv });

        _afterCommit.Enqueue(() => _events.PublishChangedAsync(reservation, table.Code));

        return ReservationMapping.ToDto(reservation, table.Code, table.Section?.Name ?? string.Empty);
    }
}

