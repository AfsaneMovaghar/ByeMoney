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
/// مدیریت انتساب مسئولان ارسال به مناطق ارسال (REGION-04).
/// از کنترلر مناطق جداست تا سیاست نبود DELETE روی خود منطقه حفظ شود.
/// </summary>
[ApiController]
[Route("api/admin/shipping-regions")]
[Authorize(Policy = PolicyNames.RequireCoursesManage)]
public sealed class AdminShippingRegionOperatorsController(ISender sender) : ControllerBase
{
    [HttpGet("operator-candidates")]
    [ProducesResponseType(typeof(IReadOnlyList<ShippingRegionOperatorCandidateResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<ShippingRegionOperatorCandidateResponse>>> ListOperatorCandidates(
        [FromQuery] string? search,
        CancellationToken ct)
    {
        return Ok(await sender.Send(new ListShippingRegionOperatorCandidatesQuery(search), ct));
    }

    [HttpGet("{regionId:guid}/operators")]
    [ProducesResponseType(typeof(IReadOnlyList<ShippingRegionOperatorResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListOperators(Guid regionId, CancellationToken ct)
    {
        var result = await sender.Send(new ListShippingRegionOperatorsQuery(regionId), ct);
        return ShippingOriginHttpResults.From(result);
    }

    [HttpPost("{regionId:guid}/operators")]
    [ProducesResponseType(typeof(ShippingRegionOperatorResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AssignOperator(
        Guid regionId,
        [FromBody] AssignShippingRegionOperatorApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(new AssignShippingRegionOperatorCommand(regionId, request.UserId), ct);
        return ShippingOriginHttpResults.From(result, StatusCodes.Status201Created);
    }

    [HttpDelete("{regionId:guid}/operators/{userId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveOperator(Guid regionId, Guid userId, CancellationToken ct)
    {
        var result = await sender.Send(new RemoveShippingRegionOperatorCommand(regionId, userId), ct);
        if (result.IsSuccess)
        {
            return NoContent();
        }

        return ShippingOriginHttpResults.From(result);
    }
}
