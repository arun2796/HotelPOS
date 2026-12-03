using System.Globalization;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Billing.Queries;

// BIL-004 (BD-12): the shares of an equal split or a by-amount split, worked out on the server so every terminal gets the same
// paise. Equal: the balance is divided into `parts` shares, the extra paise go to the first shares. ByAmount: the amounts as typed;
// the plan says what is left. Read-only: the shares are paid one by one through the normal payment endpoint.
public sealed record GetPaymentPlanQuery(int Id, PaymentPlanMode Mode, int Parts, IReadOnlyList<decimal> Amounts) : IQuery<PaymentPlanDto>, IRequirePermission
{
    public string Permission => Permissions.BillingOperate;
}

internal sealed class GetPaymentPlanHandler : IQueryHandler<GetPaymentPlanQuery, PaymentPlanDto>
{
    private const int MaxParts = 50;
    private readonly BillSteps _bills;

    public GetPaymentPlanHandler(BillSteps bills)
    {
        _bills = bills;
    }

    public async Task<Result<PaymentPlanDto>> Handle(GetPaymentPlanQuery query, CancellationToken cancellationToken)
    {
        var bill = await _bills.GetAsync(query.Id, cancellationToken);
        if (bill.IsFailure)
        {
            return bill.Error!;
        }

        var balance = bill.Value.BalanceDue;
        List<decimal> shares;
        if (query.Mode == PaymentPlanMode.Equal)
        {
            if (query.Parts is < 1 or > MaxParts)
            {
                return AppErrors.Validation("parts", $"Choose between 1 and {MaxParts.ToString(CultureInfo.InvariantCulture)} shares.");
            }

            var paise = (long)decimal.Round(balance * 100m, 0);
            var each = paise / query.Parts;
            var extra = (int)(paise % query.Parts);
            shares = Enumerable.Range(0, query.Parts).Select(i => (each + (i < extra ? 1 : 0)) / 100m).ToList();
        }
        else
        {
            if (query.Amounts.Count is < 1 or > MaxParts || query.Amounts.Any(a => a <= 0 || decimal.Round(a, 2) != a))
            {
                return AppErrors.Validation("amounts", "Enter amounts above zero with at most two decimals.");
            }

            shares = query.Amounts.ToList();
        }

        var sum = shares.Sum();
        return new PaymentPlanDto
        {
            Mode = query.Mode,
            BalanceDue = balance,
            Shares = shares.Select((amount, index) => new PaymentShareDto { Index = index + 1, Amount = amount }).ToList(),
            Remaining = balance - sum,
            IsComplete = balance > 0 && sum == balance,
        };
    }
}
