using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Reports.Queries;

public sealed record GetFloorPerformanceReportQuery(ReportQuery Input)
    : IQuery<IReadOnlyList<FloorPerformanceRowDto>>, IHasInput<ReportQuery>, IRequirePermission
{
    public string Permission => Permissions.ReportsView;
}

internal sealed class GetFloorPerformanceReportHandler : IQueryHandler<GetFloorPerformanceReportQuery, IReadOnlyList<FloorPerformanceRowDto>>
{
    private readonly IReportQueries _queries;
    private readonly ReportRanges _ranges;

    public GetFloorPerformanceReportHandler(IReportQueries queries, ReportRanges ranges)
    {
        _queries = queries;
        _ranges = ranges;
    }

    public Task<Result<IReadOnlyList<FloorPerformanceRowDto>>> Handle(GetFloorPerformanceReportQuery request, CancellationToken cancellationToken) =>
        _ranges.RunAsync(request.Input, _queries.FloorPerformanceAsync, cancellationToken);
}
