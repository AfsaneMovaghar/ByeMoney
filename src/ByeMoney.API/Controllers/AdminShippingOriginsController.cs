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
/// مدیریت مبدأهای ارسال، اطلاعات فرستنده و انتقال تکرارپذیر مبدأهای فعلی.
/// </summary>
[ApiController]
[Route("api/admin/shipping-origins")]
[Authorize(Policy = PolicyNames.RequireCoursesManage)]
public sealed class AdminShippingOriginsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<AdminShippingOriginResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<AdminShippingOriginResponse>>> List(
        [FromQuery] Guid? regionId = null,
        [FromQuery] bool? isActive = null,
        CancellationToken ct = default)
    {
        return Ok(await sender.Send(new ListAdminShippingOriginsQuery(regionId, isActive), ct));
    }

    [HttpGet("{originId}")]
    [ProducesResponseType(typeof(AdminShippingOriginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetByOriginId(string originId, CancellationToken ct)
    {
        var result = await sender.Send(new GetAdminShippingOriginQuery(originId), ct);
        return ShippingOriginHttpResults.From(result);
    }

    [HttpPost]
    [ProducesResponseType(typeof(AdminShippingOriginResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateShippingOriginApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(
            new CreateShippingOriginCommand(
                request.OriginId,
                request.DisplayName,
                request.RegionId,
                request.SenderProfile,
                request.IsActive),
            ct);
        return ShippingOriginHttpResults.From(result, StatusCodes.Status201Created);
    }

    [HttpPut("{originId}")]
    [ProducesResponseType(typeof(AdminShippingOriginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        string originId,
        [FromBody] UpdateShippingOriginApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(
            new UpdateShippingOriginCommand(originId, request.DisplayName, request.RegionId),
            ct);
        return ShippingOriginHttpResults.From(result);
    }

    [HttpPut("{originId}/sender-profile")]
    [ProducesResponseType(typeof(AdminShippingOriginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateSenderProfile(
        string originId,
        [FromBody] UpdateShippingOriginSenderProfileApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(
            new UpdateShippingOriginSenderProfileCommand(originId, request.SenderProfile),
            ct);
        return ShippingOriginHttpResults.From(result);
    }

    [HttpPut("{originId}/status")]
    [ProducesResponseType(typeof(AdminShippingOriginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetStatus(
        string originId,
        [FromBody] SetShippingOriginStatusApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(
            new SetShippingOriginStatusCommand(originId, request.IsActive),
            ct);
        return ShippingOriginHttpResults.From(result);
    }

    [HttpPost("import")]
    [ProducesResponseType(typeof(ImportShippingOriginsReport), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Import(
        [FromBody] ImportShippingOriginsApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(
            new ImportShippingOriginsCommand(
                request.DryRun,
                request.Origins,
                request.RegionMappings,
                request.UseConfiguredPostexSenders),
            ct);
        return ShippingOriginHttpResults.From(result);
    }

    [HttpGet("{originId}/settings")]
    [ProducesResponseType(typeof(AdminShippingOriginSettingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSettings(string originId, CancellationToken ct)
    {
        var result = await sender.Send(new GetAdminShippingOriginSettingQuery(originId), ct);
        return ShippingOriginHttpResults.From(result);
    }

    [HttpPut("{originId}/settings")]
    [ProducesResponseType(typeof(AdminShippingOriginSettingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpsertSettings(
        string originId,
        [FromBody] UpsertShippingOriginSettingApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(
            new UpsertShippingOriginSettingCommand(
                originId,
                request.CostMode,
                request.FixedAmountInNoor,
                request.FreeShippingThresholdInNoor,
                request.PackagingMode,
                request.PackagingAmountInNoor,
                request.CollectionType,
                request.CourierCode,
                request.ServiceType),
            ct);
        return ShippingOriginHttpResults.From(result);
    }

    [HttpPost("settings/import")]
    [ProducesResponseType(typeof(ImportShippingOriginSettingsReport), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ShippingOriginErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ImportSettings(
        [FromBody] ImportShippingOriginSettingsApiRequest request,
        CancellationToken ct)
    {
        var result = await sender.Send(
            new ImportShippingOriginSettingsCommand(
                request.DryRun,
                request.Source,
                request.OriginIds),
            ct);
        return ShippingOriginHttpResults.From(result);
    }
}
