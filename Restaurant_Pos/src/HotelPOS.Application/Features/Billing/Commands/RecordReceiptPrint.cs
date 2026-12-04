using System.Globalization;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Billing.Commands;

// PAY-004: the terminal that took the payment reports how its receipt ended (Printed or Failed). It changes only that flag: no invoice, no payment,
// no amount. A failed receipt shows as "Payment successful - receipt not printed" with a Reprint button; a later successful reprint sets Printed.
public sealed record RecordReceiptPrintCommand(int PaymentId, RecordReceiptPrintRequest Input)
    : ICommand<BillDetailDto>, IRequirePermission
{
    public string Permission => Permissions.BillingOperate;
}

internal sealed class RecordReceiptPrintHandler : ICommandHandler<RecordReceiptPrintCommand, BillDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly BillSteps _bills;

    public RecordReceiptPrintHandler(IAppDbContext db, BillSteps bills)
    {
        _db = db;
        _bills = bills;
    }

    public async Task<Result<BillDetailDto>> Handle(RecordReceiptPrintCommand command, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(command.Input.Status))
        {
            return AppErrors.Validation("status", "Unknown receipt print status.");
        }

        var payment = await _db.Payments.FirstOrDefaultAsync(p => p.Id == command.PaymentId, cancellationToken);
        if (payment is null)
        {
            return AppErrors.NotFound("Payment", command.PaymentId.ToString(CultureInfo.InvariantCulture));
        }

        // A reprint only ever improves the state: a receipt that was printed stays printed.
        var improves = !(payment.ReceiptPrintStatus == ReceiptPrintStatus.Printed && command.Input.Status != ReceiptPrintStatus.Printed);
        if (payment.ReceiptPrintStatus != command.Input.Status && improves)
        {
            payment.RecordReceiptPrint(command.Input.Status);
            await _db.SaveChangesAsync(cancellationToken);
        }

        return await _bills.GetAsync(payment.BillId, cancellationToken);
    }
}
