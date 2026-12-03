using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Print;

namespace HotelPOS.Application.Features.Print.Commands;

// PRN-006: a person opens the cash drawer without a sale ("No sale"). The terminal asks the server first and only pulses the drawer
// when this succeeds, so every manual opening is in the audit log with its reason, terminal and user. Cashier desk: the endpoint gates by
// role, there is no permission (same as reprints).
public sealed record RecordDrawerOpenedCommand(DrawerOpenRequest Input) : ICommand, IHasInput<DrawerOpenRequest>, IAuditedCommand;

public sealed class DrawerOpenRequestValidator : AbstractValidator<DrawerOpenRequest>
{
    public DrawerOpenRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Enter the reason for opening the cash drawer.").MaximumLength(PrintLimits.ReasonMaxLength);
    }
}

internal sealed class RecordDrawerOpenedHandler : ICommandHandler<RecordDrawerOpenedCommand>
{
    private readonly IAuditTrail _audit;
    private readonly ICurrentUser _currentUser;

    public RecordDrawerOpenedHandler(IAuditTrail audit, ICurrentUser currentUser)
    {
        _audit = audit;
        _currentUser = currentUser;
    }

    public Task<Result> Handle(RecordDrawerOpenedCommand command, CancellationToken cancellationToken)
    {
        _audit.Add(AuditActions.CashDrawerOpened, "CashDrawer", _currentUser.DeviceName ?? "terminal",
            newValues: new { command.Input.Reason, Device = _currentUser.DeviceName });
        return Task.FromResult(Result.Success());
    }
}
