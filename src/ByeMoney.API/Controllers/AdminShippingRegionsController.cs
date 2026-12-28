using ByeMoney.API.Contracts.ShippingOrigins;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;
using ByeMoney.Domain.Modules.Identity.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Controllers;

/// <summary>
/// مشاهده، ایجاد و مدیریت مناطق ارسال فروشگاه فعلی (بدون قابلیت حذف منطقه).
/// </summary>
[ApiController]
[Route("api/admin/shipping-regions")]
[Authorize(Policy = PolicyNames.RequireCoursesManage)]
public sealed class AdminShippingRegionsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<AdminShippingRegionResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<AdminShippingRegionResponse>>> List(CancellationToken ct)
    {
        return Ok(await sender.Send(new ListAdminShippingRegionsQuery(), ct));
    }

    [HttpGet("{regionId:guid}")]
    [ProducesResponseType(typeof(AdminShippingRegionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid regionId, CancellationToken ct)
    {
        var result = await sender.Send(new GetAdminShippingRegionQuery(regionId), ct);
        return ShippingOriginHttpResults.From(result);
    }

    [HttpPost]
    [ProducesResponseType(typeof(AdminShippingRegionResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateShippingRegionApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(
            new CreateShippingRegionCommand(request.Code, request.DisplayName, request.IsActive),
            ct);
        return ShippingOriginHttpResults.From(result, StatusCodes.Status201Created);
    }

    [HttpPut("{regionId:guid}")]
    [ProducesResponseType(typeof(AdminShippingRegionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        Guid regionId,
        [FromBody] UpdateShippingRegionApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(
            new UpdateShippingRegionCommand(regionId, request.DisplayName, request.IsActive),
            ct);
        return ShippingOriginHttpResults.From(result);
    }
}
