using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Reservations;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Commands;

// The one way guests who have not ordered yet are seated (walk-in, a booked reservation, a waitlist entry): the party gets its
// own empty draft order that holds real chairs, so nobody else can take them (FLR-002, FLR-017, FLR-019). It is the same
// path as taking an order, only without dishes: CreateOrder does the chair work, this command adds the booking or waitlist side.
public sealed record SeatPartyCommand(int TableId, SeatPartyRequest Input)
    : ICommand<OrderDetailDto>, IHasInput<SeatPartyRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class SeatPartyRequestValidator : AbstractValidator<SeatPartyRequest>
{
    public SeatPartyRequestValidator()
    {
        RuleFor(x => x.GuestCount).InclusiveBetween(FloorLimits.MinGuests, FloorLimits.MaxGuests);
        RuleFor(x => x.Notes).MaximumLength(OrderLimits.NotesMaxLength);
    }
}

internal sealed class SeatPartyHandler : ICommandHandler<SeatPartyCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly ISender _sender;
    private readonly ChairLifecycle _chairs;
    private readonly ReservationEvents _reservationEvents;
    private readonly ChairReservationSync _reservationSync;

    public SeatPartyHandler(IAppDbContext db, IClock clock, IAuditTrail audit, IAfterCommit afterCommit, ISender sender, ChairLifecycle chairs, ReservationEvents reservationEvents, ChairReservationSync reservationSync)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
        _afterCommit = afterCommit;
        _sender = sender;
        _chairs = chairs;
        _reservationEvents = reservationEvents;
        _reservationSync = reservationSync;
    }

    public async Task<Result<OrderDetailDto>> Handle(SeatPartyCommand command, CancellationToken cancellationToken)
    {
        var input = command.Input;
        if (input.ReservationId is not null && input.WaitlistEntryId is not null)
        {
            return AppErrors.Validation("reservationId", "Seat a reservation or a waitlist entry, not both.");
        }

        // One party at a time per table, then read the table and its chairs.
        await _db.LockTableAsync(command.TableId, cancellationToken);
        var table = await _db.Tables.Include(t => t.Chairs).FirstOrDefaultAsync(t => t.Id == command.TableId, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", command.TableId);
        }

        if (!table.IsActive || table.IsMerged || table.Status is TableStatus.OutOfService or TableStatus.Billing)
        {
            return AppErrors.TableNotAvailable(table.Code, TableMapping.ToDto(table));
        }

        var now = _clock.UtcNow;
        var chairNumbers = input.ChairNumbers;
        Reservation? reservation = null;
        WaitlistEntry? waiting = null;
        if (input.ReservationId is { } reservationId)
        {
            reservation = await _db.Reservations.Include(r => r.Table).FirstOrDefaultAsync(r => r.Id == reservationId, cancellationToken);
            if (reservation is null)
            {
                return AppErrors.NotFound("Reservation", reservationId);
            }

            if (reservation.TableId != table.Id)
            {
                return AppErrors.Validation("reservationId", $"Reservation {reservation.CustomerName} is for another table.");
            }

            try
            {
                reservation.Seat(now);
            }
            catch (DomainException ex)
            {
                return AppErrors.InvalidState(ex.Message);
            }

            await ReservationChairRows.FollowStatusAsync(_db, reservation, cancellationToken);

            if (input.ChairIds.Count == 0 && chairNumbers.Count == 0)
            {
                chairNumbers = reservation.GetChairNumbers();
                if (chairNumbers.Count == 0)
                {
                    // A booking that named no chairs held the whole table. The party takes one chair per guest; the hold on the rest
                    // is given up (chairs another booking holds right now stay Reserved).
                    await _reservationSync.ReleaseReservedChairsAsync(table.Id, Array.Empty<int>(), table.Code, cancellationToken, reservation.Id);
                }
            }
        }
        else if (input.WaitlistEntryId is { } waitlistId)
        {
            waiting = await _db.WaitlistEntries.FirstOrDefaultAsync(w => w.Id == waitlistId, cancellationToken);
            if (waiting is null)
            {
                return AppErrors.NotFound("WaitlistEntry", waitlistId);
            }

            try
            {
                waiting.Seat(table.Id, now);
            }
            catch (DomainException ex)
            {
                return AppErrors.InvalidState(ex.Message);
            }
        }

        var chairIds = input.ChairIds;
        if (chairIds.Count == 0 && chairNumbers.Count == 0)
        {
            // Nothing chosen: the party gets the lowest free chairs, one per guest, or is refused.
            var allocation = _chairs.AllocateFreeChairs(table, input.GuestCount);
            if (allocation.IsFailure)
            {
                return allocation.Error!;
            }

            chairIds = allocation.Value;
        }

        var created = await _sender.Send(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.DineIn,
            TableId = table.Id,
            GuestCount = input.GuestCount,
            Notes = input.Notes,
            ChairIds = chairIds,
            ChairNumbers = chairNumbers,
            ReservationId = input.ReservationId,
            Submit = false,
        }, SeatedParty: true), cancellationToken);
        if (created.IsFailure)
        {
            return created.Error!;
        }

        _audit.Add(AuditActions.PartySeated, nameof(Table), table.Id.ToString(), newValues: new
        {
            Table = table.Code,
            input.GuestCount,
            Chairs = created.Value.ChairNumbers,
            input.ReservationId,
            input.WaitlistEntryId,
        });
        if (reservation is not null)
        {
            _afterCommit.Enqueue(() => _reservationEvents.PublishChangedAsync(reservation, table.Code));
        }

        return created;
    }
}
