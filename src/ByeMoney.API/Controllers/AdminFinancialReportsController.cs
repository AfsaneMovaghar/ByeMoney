using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Queries.GetPhysicalOrderMarginsReport;
using ByeMoney.Application.Modules.Purchases.Queries.GetProductSalesLinesReport;
using ByeMoney.Application.Modules.Purchases.Queries.GetSalesProfitSummary;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Domain.Modules.Identity.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Controllers;

[ApiController]
[Route("api/admin/reports")]
[Authorize(Policy = PolicyNames.RequireFinancialReportsView)]
public sealed class AdminFinancialReportsController(ISender sender) : ControllerBase
{
    [HttpGet("product-sales-lines")]
    [ProducesResponseType(typeof(PurchasePage<ProductSalesLineReportItem>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PurchasePage<ProductSalesLineReportItem>>> GetProductSalesLines(
        [FromQuery] ProductSalesLinesFilter filter, CancellationToken ct) =>
        Ok(await sender.Send(new GetProductSalesLinesReportQuery(filter), ct));

    [HttpGet("physical-order-margins")]
    [ProducesResponseType(typeof(PhysicalOrderMarginsReport), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PhysicalOrderMarginsReport>> GetPhysicalOrderMargins(
        [FromQuery] PhysicalOrderMarginsFilter filter, CancellationToken ct) =>
        Ok(await sender.Send(new GetPhysicalOrderMarginsReportQuery(filter), ct));

    [HttpGet("sales-profit-summary")]
    [ProducesResponseType(typeof(SalesProfitSummaryReport), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<SalesProfitSummaryReport>> GetSalesProfitSummary(
        [FromQuery] SalesProfitSummaryFilter filter, CancellationToken ct) =>
        Ok(await sender.Send(new GetSalesProfitSummaryQuery(filter), ct));
}
