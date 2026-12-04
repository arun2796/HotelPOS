using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Reports.Queries;

// RPT-007: receivables. Open bills and issued invoices that are not fully paid, oldest first, with their live balance and age.
public sealed record GetOutstandingReportQuery(ReportQuery Input)
    : IQuery<IReadOnlyList<OutstandingBillRowDto>>, IHasInput<ReportQuery>, IRequirePermission
{
    public string Permission => Permissions.ReportsView;
}

internal sealed class GetOutstandingReportHandler : IQueryHandler<GetOutstandingReportQuery, IReadOnlyList<OutstandingBillRowDto>>
{
    private readonly IReportQueries _queries;
    private readonly ReportRanges _ranges;
    private readonly IClock _clock;

    public GetOutstandingReportHandler(IReportQueries queries, ReportRanges ranges, IClock clock)
    {
        _queries = queries;
        _ranges = ranges;
        _clock = clock;
    }

    public Task<Result<IReadOnlyList<OutstandingBillRowDto>>> Handle(GetOutstandingReportQuery request, CancellationToken cancellationToken) =>
        _ranges.RunAsync(request.Input, (window, ct) => _queries.OutstandingAsync(window, _clock.UtcNow, ct), cancellationToken);
}
