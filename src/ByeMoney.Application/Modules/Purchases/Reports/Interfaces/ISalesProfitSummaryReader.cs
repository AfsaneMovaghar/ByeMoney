using ByeMoney.Application.Modules.Purchases.Reports.DTOs;

namespace ByeMoney.Application.Modules.Purchases.Reports.Interfaces;

public interface ISalesProfitSummaryReader
{
    Task<SalesProfitSummaryReport> GetAsync(SalesProfitSummaryFilter filter, CancellationToken ct);
}
