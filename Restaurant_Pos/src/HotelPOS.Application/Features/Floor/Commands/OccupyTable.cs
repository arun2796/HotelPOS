using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using MediatR;

namespace HotelPOS.Application.Features.Floor.Commands;

public sealed record OccupyTableCommand(int Id, OccupyTableRequest Input)
    : ICommand<TableDto>, IHasInput<OccupyTableRequest>, IRequirePermission
{
    public string Permission => Permissions.TablesOperate;
}

public sealed class OccupyTableRequestValidator : AbstractValidator<OccupyTableRequest>
{
    public OccupyTableRequestValidator()
    {
        RuleFor(x => x.GuestCount).InclusiveBetween(FloorLimits.MinGuests, FloorLimits.MaxGuests);
        RuleFor(x => x.RowVersion).NotEmpty();
    }
}

// The keypad "Occupy" is now an adapter (FLR-002 remainder): on a table that has chairs it seats the party through SeatParty, so the
// guests take real chairs (the lowest free ones, one per guest) and a later chair pick cannot double-seat them. Only a table
// with no active chairs at all is still flagged Occupied the old way. Old clients keep calling the same route and body.
internal sealed class OccupyTableHandler : ICommandHandler<OccupyTableCommand, TableDto>
{
    private readonly FloorTables _tables;
    private readonly IClock _clock;
    private readonly ISender _sender;

    public OccupyTableHandler(FloorTables tables, IClock clock, ISender sender)
    {
        _tables = tables;
        _clock = clock;
        _sender = sender;
    }

    public async Task<Result<TableDto>> Handle(OccupyTableCommand command, CancellationToken cancellationToken)
    {
        var table = await _tables.LoadAsync(command.Id, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", command.Id);
        }

        if (!RowVersions.Matches(table.RowVersion, command.Input.RowVersion))
        {
            return AppErrors.Concurrency("table", TableMapping.ToDto(table));
        }

        if (!table.IsActive || table.Status != TableStatus.Available)
        {
            return AppErrors.TableNotAvailable(table.Code, TableMapping.ToDto(table));
        }

        if (table.Chairs.Any(c => c.IsActive))
        {
            var seated = await _sender.Send(new SeatPartyCommand(table.Id, new SeatPartyRequest { GuestCount = command.Input.GuestCount }), cancellationToken);
            if (seated.IsFailure)
            {
                return seated.Error!;
            }

            var seatedTable = await _tables.LoadAsync(command.Id, cancellationToken);
            return seatedTable is null
                ? AppErrors.NotFound("Table", command.Id)
                : TableMapping.ToDto(seatedTable);
        }

        table.Occupy(command.Input.GuestCount, _clock.UtcNow);
        return await _tables.SaveAsync(table, table.Section!.Name, publish: true, cancellationToken);
    }
}
