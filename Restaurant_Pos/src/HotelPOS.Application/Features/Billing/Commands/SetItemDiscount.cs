using System.Globalization;
using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Billing;

namespace HotelPOS.Application.Features.Billing.Commands;

// A discount on one line of an Open bill (BIL-005, BD-13), taken before the bill discount. Above the cashier's discount
// cap (MaxCashierDiscountPercent, the same setting the bill discount uses) it needs a manager's approval. Value 0 removes it.
public sealed record SetItemDiscountCommand(int Id, SetItemDiscountRequest Input)
    : ICommand<BillDetailDto>, IHasInput<SetItemDiscountRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.BillingOperate;
}

public sealed class SetItemDiscountRequestValidator : AbstractValidator<SetItemDiscountRequest>
{
    public SetItemDiscountRequestValidator()
    {
        RuleFor(x => x.RowVersion).NotEmpty();
        RuleFor(x => x.BillItemId).GreaterThan(0);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Value).GreaterThanOrEqualTo(0).LessThanOrEqualTo(BillingLimits.MaxAmount).PrecisionScale(18, 2, true);
        RuleFor(x => x.Reason).MaximumLength(BillingLimits.ReasonMaxLength);
        RuleFor(x => x.Approval!).SetValidator(new ManagerApprovalDtoValidator()).When(x => x.Approval is not null);
    }
}

internal sealed class SetItemDiscountHandler : ICommandHandler<SetItemDiscountCommand, BillDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly BillWorkflow _workflow;
    private readonly BillSteps _bills;
    private readonly BillEvents _events;
    private readonly ManagerApprovals _approvals;

    public SetItemDiscountHandler(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, BillWorkflow workflow, BillSteps bills, BillEvents events, ManagerApprovals approvals)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _workflow = workflow;
        _bills = bills;
        _events = events;
        _approvals = approvals;
    }

    public async Task<Result<BillDetailDto>> Handle(SetItemDiscountCommand command, CancellationToken cancellationToken)
    {
        var request = command.Input;
        var approvedBy = 0;
        return await _workflow.RunAsync(command.Id, request.RowVersion, claim: true,
            prepare: async scope =>
            {
                var line = scope.Bill.Items.FirstOrDefault(i => i.Id == request.BillItemId);
                if (line is null || request.Value == 0)
                {
                    return null;
                }

                var gross = line.LineGross;
                var percent = BillCalculator.DiscountPercentOf(new BillDiscountInput(request.Type, request.Value), gross);
                var cap = await _db.DecimalSettingAsync(SettingKeys.MaxCashierDiscountPercent, 10m, cancellationToken);
                if (percent <= cap)
                {
                    return null;
                }

                var approval = await _approvals.ApproveAsync(request.Approval, ApprovalActions.Discount, "a discount above your limit", cancellationToken, entityId: scope.Bill.Id);
                approvedBy = approval.IsSuccess ? approval.Value : 0;
                return approval.Error;
            },
            step: async scope =>
            {
                var bill = scope.Bill;
                bill.SetItemDiscount(request.BillItemId, request.Type, request.Value, request.Reason, await _bills.RoundOffAsync(cancellationToken), approvedBy == 0 ? null : approvedBy);
                _audit.Add(AuditActions.BillItemDiscounted, nameof(Bill), bill.Id.ToString(CultureInfo.InvariantCulture), newValues: new
                {
                    request.BillItemId,
                    Type = request.Type,
                    request.Value,
                    request.Reason,
                    ApprovedBy = approvedBy == 0 ? (int?)null : approvedBy,
                    bill.GrandTotal,
                });
                _afterCommit.Enqueue(() => _events.PublishBillUpdatedAsync(bill, BillChangeTypes.DiscountChanged));
                return null;
            },
            cancellationToken);
    }
}
