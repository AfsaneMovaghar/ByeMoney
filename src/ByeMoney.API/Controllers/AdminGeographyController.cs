using ByeMoney.API.Contracts.Geography;
using ByeMoney.Application.Modules.Geography.Commands;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Identity.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Controllers;

/// <summary>
/// اجرای دستی همگام‌سازی و گزارش تطبیق استان‌ها و شهرها از پستکس.
/// به‌صورت پیش‌فرض در حالت <c>dryRun=true</c> اجرا می‌شود و هیچ تغییری ذخیره نمی‌کند.
/// </summary>
[ApiController]
[Route("api/admin/geography")]
[Authorize(Policy = PolicyNames.RequireCoursesManage)]
public sealed class AdminGeographyController(ISender sender) : ControllerBase
{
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
                effectiveRequest.StrapiSnapshot),
            ct);

        if (result.IsSuccess)
        {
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
