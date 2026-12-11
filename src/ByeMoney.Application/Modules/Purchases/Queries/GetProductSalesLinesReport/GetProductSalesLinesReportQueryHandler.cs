using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.Interfaces;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetProductSalesLinesReport;

public sealed class GetProductSalesLinesReportQueryHandler(IProductSalesLinesReportReader reader)
    : IRequestHandler<GetProductSalesLinesReportQuery, PurchasePage<ProductSalesLineReportItem>>
{
    public Task<PurchasePage<ProductSalesLineReportItem>> Handle(
        GetProductSalesLinesReportQuery request, CancellationToken ct) =>
        reader.GetProductSalesLinesAsync(request.Filter, ct);
}
