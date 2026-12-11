using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.Interfaces;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetSalesProfitSummary;

public sealed class GetSalesProfitSummaryQueryHandler(ISalesProfitSummaryReader reader)
    : IRequestHandler<GetSalesProfitSummaryQuery, SalesProfitSummaryReport>
{
    public Task<SalesProfitSummaryReport> Handle(GetSalesProfitSummaryQuery request, CancellationToken ct) =>
        reader.GetAsync(request.Filter, ct);
}
