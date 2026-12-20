using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Controllers;

/// <summary>
/// فهرست عمومی مبدأهای فعال ارسال برای مصرف کاتالوگ (بدون اطلاعات شخصی فرستنده).
/// </summary>
[ApiController]
[Route("api/shipping-origins")]
[AllowAnonymous]
public sealed class ShippingOriginsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<CatalogShippingOriginResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<CatalogShippingOriginResponse>>> ListActive(
        [FromQuery] string? regionCode = null,
        CancellationToken ct = default)
    {
        return Ok(await sender.Send(new ListCatalogShippingOriginsQuery(regionCode), ct));
    }
}
