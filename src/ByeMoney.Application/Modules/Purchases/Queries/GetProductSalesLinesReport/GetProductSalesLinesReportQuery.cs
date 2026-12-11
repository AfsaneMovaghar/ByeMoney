using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetProductSalesLinesReport;

public sealed record GetProductSalesLinesReportQuery(ProductSalesLinesFilter Filter)
    : IRequest<PurchasePage<ProductSalesLineReportItem>>;
