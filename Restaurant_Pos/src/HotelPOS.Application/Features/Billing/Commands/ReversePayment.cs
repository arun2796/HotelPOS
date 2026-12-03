using System.Globalization;
using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Shifts;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Billing;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Billing.Commands;

// Undoes a payment taken by mistake on a Finalized invoice (BIL-002, BD-16) so the cashier can take it again with the right
// method, or reopen / void the invoice. A manager approves (payment-reverse). Today's business day only, like a refund: the
// money goes back from the current shift, and a closed day never changes.
public sealed record ReversePaymentCommand(int Id, ReversePaymentRequest Input, Guid IdempotencyKey)
    : ICommand<BillDetailDto>, IHasInput<ReversePaymentRequest>, IRequirePermission, IAuditedCommand, IBusinessDayGuarded
{
    public BusinessDayScope BusinessDayScope => BusinessDayScope.Today;

    public string Permission => Permissions.BillingOperate;
}

public sealed class ReversePaymentRequestValidator : AbstractValidator<ReversePaymentRequest>
{
    public ReversePaymentRequestValidator()
    {
        RuleFor(x => x.RowVersion).NotEmpty();
        RuleFor(x => x.PaymentId).GreaterThan(0);
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Enter the reason for the reversal.").MaximumLength(BillingLimits.ReasonMaxLength);
        RuleFor(x => x.Approval!).SetValidator(new ManagerApprovalDtoValidator()).When(x => x.Approval is not null);
    }
}

internal sealed class ReversePaymentHandler : ICommandHandler<ReversePaymentCommand, BillDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly BillWorkflow _workflow;
    private readonly BillSteps _bills;
    private readonly BillEvents _events;
    private readonly ManagerApprovals _approvals;
    private readonly ShiftSteps _shifts;

    public ReversePaymentHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        ICurrentUser currentUser,
        IClock clock,
        BillWorkflow workflow,
        BillSteps bills,
        BillEvents events,
        ManagerApprovals approvals,
        ShiftSteps shifts)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _currentUser = currentUser;
        _clock = clock;
        _workflow = workflow;
        _bills = bills;
        _events = events;
        _approvals = approvals;
        _shifts = shifts;
    }

    public async Task<Result<BillDetailDto>> Handle(ReversePaymentCommand command, CancellationToken cancellationToken)
    {
        var (id, request, idempotencyKey) = (command.Id, command.Input, command.IdempotencyKey);
        if (await _db.Payments.AnyAsync(p => p.IdempotencyKey == idempotencyKey, cancellationToken))
        {
            return await _bills.GetAsync(id, cancellationToken);
        }

        var approvedBy = 0;
        ShiftAttribution attribution = new(null, null, null);
        return await _workflow.RunAsync(id, request.RowVersion, claim: false,
            prepare: async scope =>
            {
                // Cash goes back from the drawer of the cashier doing the reversal (BD-16); other methods need a shift while the setting says so.
                var original = scope.Bill.Payments.FirstOrDefault(p => p.Id == request.PaymentId && !p.IsRefund);
                var originalIsCash = original is not null
                    && await _db.PaymentMethods.AsNoTracking().Where(m => m.Id == original.PaymentMethodId).Select(m => m.Code).FirstOrDefaultAsync(cancellationToken) == PaymentMethodCodes.Cash;
                var needsShift = originalIsCash || await _db.BoolSettingAsync(SettingKeys.CashRequireShiftForNonCash, true, cancellationToken);
                var attributed = await _shifts.AttributeAsync(needsShift, request.WithoutShift, null, cancellationToken);
                if (attributed.IsFailure)
                {
                    return attributed.Error;
                }

                attribution = attributed.Value;
                var approval = await _approvals.ApproveAsync(request.Approval, ApprovalActions.PaymentReverse, "reversing a payment", cancellationToken, entityId: scope.Bill.Id);
                approvedBy = approval.IsSuccess ? approval.Value : 0;
                return approval.Error;
            },
            step: scope =>
            {
                var bill = scope.Bill;
                var reversal = bill.ReversePayment(request.PaymentId, request.Reason, _bills.UserId, _currentUser.DeviceId, idempotencyKey, _clock.UtcNow);
                if (attribution.ShiftId is { } shiftId)
                {
                    reversal.RecordInShift(shiftId);
                }

                _audit.Add(AuditActions.PaymentReversed, nameof(Bill), bill.Id.ToString(CultureInfo.InvariantCulture), newValues: new
                {
                    bill.InvoiceNumber,
                    PaymentId = request.PaymentId,
                    Amount = -reversal.Amount,
                    Reason = reversal.RefundReason,
                    bill.PaidAmount,
                    ApprovedBy = approvedBy,
                    CashShiftId = attribution.ShiftId,
                    OnBehalfOfCashierId = attribution.OnBehalfOfCashierId,
                    NoShiftApprovedBy = attribution.NoShiftApprovedBy,
                });
                _afterCommit.Enqueue(() => _events.PublishBillUpdatedAsync(bill, BillChangeTypes.PaymentReversed));
                return Task.FromResult<AppError?>(null);
            },
            cancellationToken);
    }
}
