using ByeMoney.API.Authentication;
using ByeMoney.API.Contracts.Geography;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Controllers;

/// <summary>
/// ارائهٔ مجموعهٔ کامل و سازگار استان‌ها و شهرها برای همگام‌سازی یک‌طرفهٔ Strapi.
/// این مسیر عمومی نیست و صرفاً با کلید اختصاصی <c>STRAPI_TO_BYEMONEY_SERVICE_KEY</c> محافظت می‌شود.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/integrations/geography/v1")]
public sealed class GeographyIntegrationController(ISender sender) : ControllerBase
{
    [HttpGet("dataset")]
    [ServiceFilter(typeof(StrapiServiceKeyFilter))]
    [ProducesResponseType(typeof(GeographyDatasetDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(GeographyErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(GeographyErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(GeographyErrorResponse), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetDataset(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        var result = await sender.Send(new GetGeographyDatasetQuery(), ct);

        if (result.IsSuccess)
        {
            return Ok(result.Value);
        }

        var error = new GeographyErrorResponse(
            result.ErrorCode ?? GeographyReadErrorCodes.DatasetInconsistent,
            result.ErrorMessage ?? string.Empty);

        return result.ErrorCode switch
        {
            GeographyReadErrorCodes.DatasetEmpty => Conflict(error),
            _ => StatusCode(StatusCodes.Status500InternalServerError, error)
        };
    }
}
