using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.Interfaces;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetPhysicalOrderMarginsReport;

public sealed class GetPhysicalOrderMarginsReportQueryHandler(IPhysicalOrderMarginsReportReader reader)
    : IRequestHandler<GetPhysicalOrderMarginsReportQuery, PhysicalOrderMarginsReport>
{
    public Task<PhysicalOrderMarginsReport> Handle(
        GetPhysicalOrderMarginsReportQuery request, CancellationToken ct) =>
        reader.GetAsync(request.Filter, ct);
}
