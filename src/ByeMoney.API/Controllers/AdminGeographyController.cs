using ByeMoney.API.Contracts.Geography;
using ByeMoney.Application.Modules.Geography.Commands;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Queries;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Identity.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Controllers;

/// <summary>
/// مدیریت خواندن و همگام‌سازی دستی استان‌ها و شهرها از پستکس.
/// همگام‌سازی به‌صورت پیش‌فرض در حالت <c>dryRun=true</c> اجرا می‌شود و هیچ تغییری ذخیره نمی‌کند.
/// </summary>
[ApiController]
[Route("api/admin/geography")]
[Authorize(Policy = PolicyNames.RequireCoursesManage)]
public sealed class AdminGeographyController(ISender sender) : ControllerBase
{
    [HttpGet("provinces")]
    [ProducesResponseType(typeof(IReadOnlyList<GeographyProvinceDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<GeographyProvinceDto>>> ListProvinces(
        CancellationToken ct)
    {
        return Ok(await sender.Send(new ListAdminProvincesQuery(), ct));
    }

    [HttpGet("provinces/{provinceId}/cities")]
    [ProducesResponseType(typeof(IReadOnlyList<GeographyCityDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(GeographyErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(GeographyErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListCities(
        string provinceId,
        CancellationToken ct)
    {
        // بدون محدودیت مسیر :guid تا شناسه با فرمت نامعتبر به 400 تبدیل شود نه 404.
        if (!Guid.TryParse(provinceId, out var parsedProvinceId) || parsedProvinceId == Guid.Empty)
        {
            return BadRequest(new GeographyErrorResponse(
                GeographyReadErrorCodes.InvalidProvinceId,
                ApplicationErrors.Geography_InvalidProvinceId));
        }

        var result = await sender.Send(new ListAdminProvinceCitiesQuery(parsedProvinceId), ct);

        if (result.IsSuccess)
        {
            return Ok(result.Value);
        }

        var error = new GeographyErrorResponse(
            result.ErrorCode ?? GeographyReadErrorCodes.ProvinceNotFound,
            result.ErrorMessage ?? string.Empty);

        return result.Status switch
        {
            ResultStatus.NotFound => NotFound(error),
            _ => BadRequest(error)
        };
    }

    [HttpPost("sync")]
    [ProducesResponseType(typeof(SyncGeographyReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(GeographyErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(GeographyErrorResponse), StatusCodes.Status502BadGateway)]
    [ProducesResponseType(typeof(GeographyErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(typeof(GeographyErrorResponse), StatusCodes.Status504GatewayTimeout)]
    public async Task<IActionResult> Sync(
        [FromBody] SyncGeographyApiRequest? request,
        CancellationToken ct)
    {
        var effectiveRequest = request ?? new SyncGeographyApiRequest();

        var result = await sender.Send(
            new SyncGeographyCommand(
                effectiveRequest.DryRun,
                effectiveRequest.ExpectedFingerprint,
                effectiveRequest.StrapiSnapshot,
                effectiveRequest.ReferenceCodes),
            ct);

        if (result.IsSuccess)
        {
            if (result.Value.FailureErrorCode is not null)
            {
                return StatusCode(
                    StatusCodes.Status502BadGateway,
                    new GeographyErrorResponse(
                        result.Value.FailureErrorCode,
                        result.Value.FailureMessage ?? ApplicationErrors.GeographySync_InvalidPayload,
                        Issues: result.Value.Report.Issues));
            }

            if (result.Value.IsBlocked && !result.Value.Report.DryRun)
            {
                return Conflict(new GeographyErrorResponse(
                    GeographySyncErrorCodes.Blocked,
                    ApplicationErrors.GeographySync_Blocked,
                    result.Value.Report));
            }

            return Ok(result.Value.Report);
        }

        var error = new GeographyErrorResponse(
            result.ErrorCode ?? "GEOGRAPHY_SYNC_ERROR",
            result.ErrorMessage ?? string.Empty);

        return result.ErrorCode switch
        {
            GeographySyncErrorCodes.NotConfigured =>
                StatusCode(StatusCodes.Status503ServiceUnavailable, error),
            GeographySyncErrorCodes.UpstreamTimeout =>
                StatusCode(StatusCodes.Status504GatewayTimeout, error),
            GeographySyncErrorCodes.UpstreamFailed or GeographySyncErrorCodes.InvalidPayload =>
                StatusCode(StatusCodes.Status502BadGateway, error),
            _ when result.Status == ResultStatus.Conflict =>
                Conflict(error),
            _ => BadRequest(error)
        };
    }
}
