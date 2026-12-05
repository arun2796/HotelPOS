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
// tax, payment or shift rule: it only strings together the commands that already own those rules. It is ONE transaction (the inner commands
// join this command's transaction): if any step fails everything, withdrawals included, is rolled back and the error says nothing changed.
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

        // Phase 49 (BIL-012): a split order may be combined too. Every live bill of each chosen order is affected (they are one
        // table's cheque), so all of them must be unpaid and Open; the split is undone and one bill covers the merged order.
        var orderIds = bills.Select(b => b.OrderId).Distinct().ToList();
        if (orderIds.Count < 2)
        {
            return AppErrors.BusinessRule("Choose bills of at least two different orders to combine.");
        }

        var now = _clock.UtcNow;
        var liveBills = await _db.Bills.AsNoTracking()
            .Where(b => orderIds.Contains(b.OrderId) && b.Status != BillStatus.Voided)
            .OrderBy(b => b.BillNumber)
            .ToListAsync(cancellationToken);

        // PX-BILLING (audit 1): the command touches exactly the bills the cashier chose. A part of a split bill that was not chosen
        // is NOT pulled in silently (the confirmation showed only the chosen bills); the cashier must tick every part, so what the
        // counter previewed and what the server changes are the same list.
        var missing = liveBills.Where(b => !ids.Contains(b.Id)).ToList();
        if (missing.Count > 0)
        {
            var names = string.Join(", ", missing.Select(b => $"bill {b.BillNumber}"));
            return AppErrors.BusinessRule(
                $"Part of a split bill was left out ({names}). Tick every part of a split bill to combine it. Nothing was changed.");
        }
        foreach (var bill in liveBills)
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

        var targetOrderId = bills.First(b => b.Id == ids[0]).OrderId;
        var sourceOrderIds = orderIds.Where(id => id != targetOrderId).ToList();

        foreach (var orderId in orderIds)
        {
            var version = await _db.Orders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.RowVersion).FirstAsync(cancellationToken);
            var withdrawn = await _sender.Send(new WithdrawBillRequestCommand(orderId, Reason, RowVersions.Encode(version)), cancellationToken);
            if (withdrawn.IsFailure)
            {
                return Failed(withdrawn.Error!, "Nothing was changed.");
            }
        }

        var versions = new Dictionary<int, string>();
        foreach (var orderId in orderIds)
        {
            var version = await _db.Orders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.RowVersion).FirstAsync(cancellationToken);
            versions[orderId] = RowVersions.Encode(version);
        }

        var combined = await _sender.Send(new ConsolidateOrdersCommand(targetOrderId, sourceOrderIds, versions, Reason, RequireRowVersions: true, FromCounterCombine: true), cancellationToken);
        if (combined.IsFailure)
        {
            return Failed(combined.Error!, "Nothing was changed.");
        }

        var requested = await _sender.Send(new RequestBillCommand(targetOrderId), cancellationToken);
        return requested.IsFailure ? Failed(requested.Error!, "Nothing was changed.") : requested;
    }

    private static AppError Failed(AppError inner, string hint) =>
        inner with { Message = $"{inner.Message} {hint}" };
}
