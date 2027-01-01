using ByeMoney.API.Contracts.Carts;
using ByeMoney.API.Contracts.Purchases;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Commands.AdminCartOrder;
using ByeMoney.Application.Modules.Purchases.Commands.CreatePhysicalShipment;
using ByeMoney.Application.Modules.Purchases.Commands.RecordManualCarrierCost;
using ByeMoney.Application.Modules.Purchases.Commands.ResetPostexShipment;
using ByeMoney.Domain.Modules.Identity.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Controllers;

[ApiController]
[Route("api/admin/carts")]
[Authorize(Policy = PolicyNames.RequireCoursesManage)]
public sealed class AdminCartOrdersController(ISender sender) : ControllerBase
{
    /// <summary>
    /// ثبت دستی سفارش دوره و فصل روی سبد بای‌مانی به‌نام کاربر و پرداخت فوری از کیف او، یا ثبت رایگان با علت.
    /// </summary>
    [HttpPost("orders")]
    [ProducesResponseType(typeof(CartResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(CartErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(CartErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(CartErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create(
        [FromBody] AdminCartOrderApiRequest request,
        CancellationToken ct)
    {
        var command = new AdminCartOrderCommand(
            request.CartId,
            request.BeneficiaryExternalUserId,
            request.Items,
            request.IsFree,
            request.FreeReason);
        var result = await sender.Send(command, ct);
        return CartHttpResults.From(result);
    }

    /// <summary>
    /// ساخت یک مرسوله نزد واسط پستی برای همهٔ اقلام فیزیکیِ فعال این سبد.
    /// «ارسال‌شده» فقط با کد پستی واقعی ثبت می‌شود.
    /// </summary>
    [HttpPost("{cartId:guid}/shipments")]
    [ProducesResponseType(typeof(CreatePhysicalShipmentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CreatePhysicalShipmentResponse>> CreateShipment(
        Guid cartId,
        [FromBody] CreatePhysicalShipmentApiRequest? request,
        CancellationToken ct)
    {
        return Ok(await sender.Send(
            new CreatePhysicalShipmentCommand(
                cartId, request?.Provider, request?.BoxTypeId, request?.TotalWeightGrams, request?.ItemsVersion), ct));
    }

    public sealed record ResetPostexShipmentRequest(string ParcelId, string Reason, bool NeverHandedOver,
        string? CancellationRequestNumber = null);
    public sealed record ConfirmPostexCancellationRequest(string ParcelId);
    public sealed record ConfirmPostexRefundRequest(string Evidence);

    [HttpPost("{cartId:guid}/shipments/reset-postex")]
    public async Task<IActionResult> ResetPostexShipment(Guid cartId, ResetPostexShipmentRequest request, CancellationToken ct)
    {
        await sender.Send(new ResetPostexShipmentCommand(cartId, request.ParcelId, request.Reason,
            request.NeverHandedOver, request.CancellationRequestNumber), ct);
        return NoContent();
    }

    [HttpPost("{cartId:guid}/shipments/confirm-postex-cancellation")]
    public async Task<IActionResult> ConfirmPostexCancellation(Guid cartId, ConfirmPostexCancellationRequest request, CancellationToken ct)
    {
        await sender.Send(new ConfirmPostexCancellationCommand(cartId, request.ParcelId), ct);
        return NoContent();
    }

    [HttpPost("{cartId:guid}/shipments/confirm-postex-refund")]
    public async Task<IActionResult> ConfirmPostexRefund(Guid cartId, ConfirmPostexRefundRequest request, CancellationToken ct)
    {
        await sender.Send(new ConfirmPostexRefundCommand(cartId, request.Evidence), ct);
        return NoContent();
    }

    /// <summary>ثبت یا اصلاح هزینهٔ واقعی ارسال دستی در سطح سبد.</summary>
    [HttpPut("{cartId:guid}/manual-carrier-cost")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordManualCarrierCost(
        Guid cartId, [FromBody] RecordManualCarrierCostApiRequest request, CancellationToken ct)
    {
        await sender.Send(new RecordManualCarrierCostCommand(cartId, request.ActualCarrierCostInToman), ct);
        return NoContent();
    }
}
