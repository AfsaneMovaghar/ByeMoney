using System.Text.Json.Serialization;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PreviewBody(BatchItem[] Items, string? CouponCode);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CheckoutBody(Guid BatchId, BatchItem[] Items, string? CouponCode, CheckoutReplaceTarget? ReplaceTarget = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PayBody(Guid QuoteVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CancelBody();

[Authorize]
[Route("api/checkout-batches")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CheckoutBatchesController(ISender sender) : ControllerBase
{
    [HttpPost("preview")]
    public Task<IActionResult> Preview([FromBody] PreviewBody? body) =>
        Send(new(BatchAction.Preview, Items: body?.Items, Coupon: body?.CouponCode));

    [HttpPost("checkout")]
    public Task<IActionResult> Checkout([FromBody] CheckoutBody? body) =>
        Send(new(BatchAction.Checkout, body?.BatchId ?? default, Items: body?.Items, Coupon: body?.CouponCode, ReplaceTarget: body?.ReplaceTarget));

    [HttpGet("active")]
    public Task<IActionResult> Active() => Send(new(BatchAction.Active));

    [HttpGet("{id:guid}")]
    public Task<IActionResult> Get(Guid id) => Send(new(BatchAction.Get, id));

    [HttpGet("by-topup/{id:guid}")]
    public Task<IActionResult> ByTopUp(Guid id) => Send(new(BatchAction.ByTopUp, id));

    [HttpPost("{id:guid}/pay")]
    public Task<IActionResult> Pay(Guid id, [FromBody] PayBody? body) =>
        Send(new(BatchAction.Pay, id, body?.QuoteVersion ?? default));

    [HttpPost("{id:guid}/cancel")]
    public Task<IActionResult> Cancel(Guid id, [FromBody] CancelBody? body) =>
        Send(new(BatchAction.Cancel, body is null ? Guid.Empty : id));

    private async Task<IActionResult> Send(BatchRequest request)
    {
        try
        {
            if (ModelState.IsValid)
            {
                var result = await sender.Send(request, HttpContext.RequestAborted);
                return result.Status == 204 ? NoContent() : StatusCode(result.Status,
                    (object?)result.Error ?? (object?)result.Preview ?? (object?)result.Payment ?? result.View);
            }
        }
        catch (FluentValidation.ValidationException)
        {
            return Invalid();
        }
        return Invalid();
    }

    private BadRequestObjectResult Invalid() =>
        BadRequest(new BatchError("BATCH_INVALID", CartErrors.Invalid, null, []));
}
