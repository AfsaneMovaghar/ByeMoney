using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetSalesProfitSummary;

public sealed record GetSalesProfitSummaryQuery(SalesProfitSummaryFilter Filter)
    : IRequest<SalesProfitSummaryReport>;
