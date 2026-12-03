using System.Globalization;
using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Billing;

namespace HotelPOS.Application.Features.Billing.Commands;

// PAY-003: confirms or rejects a payment of a Gateway method that waits as Pending. Only the confirmation makes the money count
// (PaidAmount, shift, reports); the bill settles here if it is now covered. The row keeps the shift it was taken in.
public sealed record VerifyPaymentCommand(int Id, int PaymentId, VerifyPaymentRequest Input)
    : ICommand<BillDetailDto>, IHasInput<VerifyPaymentRequest>, IRequirePermission, IAuditedCommand, IBusinessDayGuarded
{
    public BusinessDayScope BusinessDayScope => new(Id);

    public string Permission => Permissions.BillingOperate;
}

public sealed class VerifyPaymentRequestValidator : AbstractValidator<VerifyPaymentRequest>
{
    public VerifyPaymentRequestValidator()
    {
        RuleFor(x => x.RowVersion).NotEmpty();
        RuleFor(x => x.ExternalTxnId).MaximumLength(100);
        RuleFor(x => x.ExternalTxnId).NotEmpty().When(x => x.Verified).WithMessage("Enter the transaction id of the confirmed payment.");
    }
}

internal sealed class VerifyPaymentHandler : ICommandHandler<VerifyPaymentCommand, BillDetailDto>
{
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly BillWorkflow _workflow;
    private readonly BillSteps _bills;
    private readonly BillEvents _events;

    public VerifyPaymentHandler(IAuditTrail audit, IAfterCommit afterCommit, IClock clock, BillWorkflow workflow, BillSteps bills, BillEvents events)
    {
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _workflow = workflow;
        _bills = bills;
        _events = events;
    }

    public Task<Result<BillDetailDto>> Handle(VerifyPaymentCommand command, CancellationToken cancellationToken)
    {
        var (id, request) = (command.Id, command.Input);
        return _workflow.RunAsync(id, request.RowVersion, claim: true,
            prepare: _ => Task.FromResult<AppError?>(null),
            step: async scope =>
            {
                var bill = scope.Bill;
                var payment = bill.VerifyPayment(command.PaymentId, request.Verified, request.ExternalTxnId, _bills.UserId, _clock.UtcNow);
                _workflow.AuditWithInvoiceNumber(() => _audit.Add(AuditActions.PaymentVerified, nameof(Bill), bill.Id.ToString(CultureInfo.InvariantCulture), newValues: new
                {
                    bill.InvoiceNumber,
                    PaymentId = payment.Id,
                    payment.Amount,
                    Verified = request.Verified,
                    payment.ExternalTxnId,
                    BalanceDue = bill.BalanceDue,
                }));

                if (bill.Status == BillStatus.Settled)
                {
                    await _workflow.SettleAsync(scope, cancellationToken);
                }
                else
                {
                    _afterCommit.Enqueue(() => _events.PublishBillUpdatedAsync(bill, BillChangeTypes.PaymentVerified));
                }

                return null;
            },
            cancellationToken);
    }
}
