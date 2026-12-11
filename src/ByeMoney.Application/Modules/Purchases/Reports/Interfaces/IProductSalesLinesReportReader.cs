using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;

namespace ByeMoney.Application.Modules.Purchases.Reports.Interfaces;

public interface IProductSalesLinesReportReader
{
    Task<PurchasePage<ProductSalesLineReportItem>> GetProductSalesLinesAsync(
        ProductSalesLinesFilter filter, CancellationToken ct);
}
