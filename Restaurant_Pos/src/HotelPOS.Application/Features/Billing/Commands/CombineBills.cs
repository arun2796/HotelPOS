using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Billing.Commands;

// BIL-012: two counter customers join into one bill after their bills were already requested. The unpaid bills are taken back (withdrawn),
// the orders are combined (the existing consolidation rules and kitchen/stock handling apply unchanged), and one new bill is requested for the
// combined order. Allowed only while every bill is Open (not finalized, nothing paid) and not held at another counter. Nothing here changes a
// tax, payment or shift rule: it only strings together the commands that already own those rules. If a step fails, the bills already taken back
// stay withdrawn (a safe state: the orders are open again) and the error says so.
public sealed record CombineBillsCommand(CombineBillsRequest Input)
    : ICommand<BillDetailDto>, IHasInput<CombineBillsRequest>, IRequirePermission
{
    public string Permission => Permissions.BillingOperate;
}

public sealed class CombineBillsRequestValidator : AbstractValidator<CombineBillsRequest>
{
    public CombineBillsRequestValidator()
    {
        RuleFor(x => x.BillIds).NotEmpty().Must(ids => ids.Count is >= 2 and <= 6 && ids.Distinct().Count() == ids.Count)
            .WithMessage("Choose two to six different bills to combine.");
    }
}

internal sealed class CombineBillsHandler : ICommandHandler<CombineBillsCommand, BillDetailDto>
{
    private const string Reason = "Combined at the counter";

    private readonly IAppDbContext _db;
    private readonly ISender _sender;
    private readonly BillSteps _bills;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public CombineBillsHandler(IAppDbContext db, ISender sender, BillSteps bills, ICurrentUser currentUser, IClock clock)
    {
        _db = db;
        _sender = sender;
        _bills = bills;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<Result<BillDetailDto>> Handle(CombineBillsCommand command, CancellationToken cancellationToken)
    {
        var ids = command.Input.BillIds;
        var bills = await _db.Bills.AsNoTracking().Where(b => ids.Contains(b.Id)).ToListAsync(cancellationToken);
        if (bills.Count != ids.Count)
        {
            return AppErrors.NotFound("Bill", ids.First(id => bills.All(b => b.Id != id)));
        }

        var now = _clock.UtcNow;
        foreach (var bill in bills)
        {
            if (bill.Status != BillStatus.Open || bill.PaidAmount > 0)
            {
                return AppErrors.InvoiceFinalized(bill.BillNumber, await _bills.DetailAsync(bill.Id, cancellationToken));
            }

            if (bill.IsHeldByOther(_bills.UserId, _currentUser.DeviceId, now) && !_bills.IsManager)
            {
                return AppErrors.BillClaimed(await _bills.HolderAsync(bill, cancellationToken), await _bills.DetailAsync(bill.Id, cancellationToken));
            }
        }

        var orderIds = bills.Select(b => b.OrderId).Distinct().ToList();
        if (orderIds.Count != bills.Count)
        {
            return AppErrors.BusinessRule("Two of these bills belong to the same order (a split bill). Pay them separately.");
        }

        // An order with several live bills (a split) cannot be taken back as one request.
        var liveBills = await _db.Bills.AsNoTracking()
            .CountAsync(b => orderIds.Contains(b.OrderId) && b.Status != BillStatus.Voided, cancellationToken);
        if (liveBills != bills.Count)
        {
            return AppErrors.BusinessRule("One of these orders has a split bill. Combine works only for orders with a single unpaid bill.");
        }

        var targetOrderId = bills.First(b => b.Id == ids[0]).OrderId;
        var sourceOrderIds = orderIds.Where(id => id != targetOrderId).ToList();

        foreach (var orderId in orderIds)
        {
            var version = await _db.Orders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.RowVersion).FirstAsync(cancellationToken);
            var withdrawn = await _sender.Send(new WithdrawBillRequestCommand(orderId, Reason, RowVersions.Encode(version)), cancellationToken);
            if (withdrawn.IsFailure)
            {
                return Failed(withdrawn.Error!, "Bills taken back so far stay withdrawn; request them again from the order.");
            }
        }

        var versions = new Dictionary<int, string>();
        foreach (var orderId in orderIds)
        {
            var version = await _db.Orders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.RowVersion).FirstAsync(cancellationToken);
            versions[orderId] = RowVersions.Encode(version);
        }

        var combined = await _sender.Send(new ConsolidateOrdersCommand(targetOrderId, sourceOrderIds, versions, Reason, RequireRowVersions: true), cancellationToken);
        if (combined.IsFailure)
        {
            return Failed(combined.Error!, "The bills were taken back but the orders could not be combined; request the bills again from the orders.");
        }

        var requested = await _sender.Send(new RequestBillCommand(targetOrderId), cancellationToken);
        return requested.IsFailure ? Failed(requested.Error!, "The orders are combined; request the bill again from the order.") : requested;
    }

    private static AppError Failed(AppError inner, string hint) =>
        inner with { Message = $"{inner.Message} {hint}" };
}
