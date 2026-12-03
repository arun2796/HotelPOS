using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Billing;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Kitchen.Commands;

// KIT-005: a Ready ticket goes back to the stove. Needs kitchen.recall and a reason (and a manager approval when
// Kitchen.RecallNeedsApproval is on); the order's waiter is told with KitchenTicketRecalled. The audit row keeps the reason.
public sealed record RecallKitchenTicketCommand(int Id, RecallRequest Input)
    : ICommand<KitchenTicketDto>, IHasInput<RecallRequest>, IRequirePermission, IAuditedCommand
{
    // Older callers (pre-Phase-8 clients and code) that send no reason.
    public RecallKitchenTicketCommand(int id)
        : this(id, new RecallRequest { Reason = RecallRequest.LegacyReason })
    {
    }

    public string Permission => Permissions.KitchenRecall;
}

public sealed class RecallRequestValidator : AbstractValidator<RecallRequest>
{
    public RecallRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Enter the reason for recalling the ticket.").MaximumLength(300);
    }
}

internal sealed class RecallKitchenTicketHandler : ICommandHandler<RecallKitchenTicketCommand, KitchenTicketDto>
{
    private readonly KitchenTickets _tickets;
    private readonly IAppDbContext _db;
    private readonly ManagerApprovals _approvals;
    private readonly IClock _clock;
    private readonly IRealtimeNotifier _realtime;
    private readonly ICurrentUser _currentUser;

    public RecallKitchenTicketHandler(KitchenTickets tickets, IAppDbContext db, ManagerApprovals approvals, IClock clock, IRealtimeNotifier realtime, ICurrentUser currentUser)
    {
        _tickets = tickets;
        _db = db;
        _approvals = approvals;
        _clock = clock;
        _realtime = realtime;
        _currentUser = currentUser;
    }

    public async Task<Result<KitchenTicketDto>> Handle(RecallKitchenTicketCommand command, CancellationToken cancellationToken)
    {
        int? approverId = null;
        if (await _db.BoolSettingAsync(SettingKeys.KitchenRecallNeedsApproval, false, cancellationToken) && !HotelPOS.Application.Features.Security.ApprovalRules.CallerMayAct(_currentUser, ApprovalActions.Void))
        {
            if (command.Input.Approval is null)
            {
                return AppErrors.ApprovalRequired("recall a ready ticket");
            }

            var approval = await _approvals.ApproveAsync(command.Input.Approval, ApprovalActions.Void, $"Recall ticket {command.Id}", cancellationToken);
            if (approval.IsFailure)
            {
                return approval.Error!;
            }

            approverId = approval.Value;
        }

        var reason = command.Input.Reason.Trim();
        return await _tickets.ChangeAsync(
            command.Id,
            AuditActions.KitchenTicketRecalled,
            (t, _, now) => t.Recall(reason, now),
            cancellationToken,
            audit: t => new { t.TicketNumber, t.Status, Order = t.Order!.OrderNumber, Reason = reason, ApproverId = approverId, t.RecallCount },
            afterCommit: t => _realtime.PublishAsync(HubEvents.KitchenTicketRecalled, new KitchenTicketRecalledEvent
            {
                OccurredAtUtc = _clock.UtcNow,
                EntityId = t.Id,
                EntityVersion = RowVersions.Encode(t.RowVersion),
                TicketId = t.Id,
                TicketNumber = t.TicketNumber,
                OrderId = t.OrderId,
                OrderNumber = t.Order!.OrderNumber,
                TableCode = t.TableLabelAtCreate ?? t.Order.Table?.Code ?? string.Empty,
                StationId = t.PreparationStationId,
                WaiterId = t.Order.WaiterId,
                Reason = reason,
            }, KitchenAudiences.Monitoring(t.PreparationStationId, t.Order.WaiterId), CancellationToken.None));
    }
}
