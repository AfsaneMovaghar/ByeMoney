using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Notifications.Interfaces;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Constants;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.DTOs;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Application.Modules.Wallet.DTOs;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.Ledgers;

namespace ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Services;

/// <summary>
/// هماهنگی لغو کالای فیزیکی طبق D09: کاربر فقط کل بخش فیزیکی سبد خودش و ادمین قلم یا تعداد را پیش از ارسال لغو می‌کند.
/// برگشت عادی و هدیه جدا و زیر شناسهٔ تراکنش همان عملیات، با مرجع همان قلم یا سبدِ ثبت خرید (ثبت معکوس D05).
/// </summary>
public sealed class PhysicalCancellationService(
    IPhysicalCancellationStore store,
    ICartStore carts,
    CartService cartService,
    INoorCreditService noorCredit,
    PhysicalRestockService restock,
    IOrderNotificationPublisher? notificationPublisher = null)
{
    public async Task<Result<PhysicalCancellationPreviewResponse>> PreviewForBuyerAsync(
        Guid buyerId, Guid cartId, CancellationToken ct)
    {
        var cart = VisibleCart(await carts.FindAsync(cartId, buyerId, ct));
        var unpaid = CheckBuyerCart(cart);
        if (unpaid is not null)
        {
            return Copy<PhysicalCancellationPreviewResponse>(unpaid);
        }

        if (cart!.Status != CartStatus.Paid)
        {
            return Result<PhysicalCancellationPreviewResponse>.Success(new PhysicalCancellationPreviewResponse(
                cartId, nameof(PhysicalCancellationOutcome.ReservationReleased), [], 0m, 0m, 0m, []));
        }

        var purchases = await store.GetPurchasesAsync(cartId, ct);
        var plan = await PlanAsync(cart, purchases, BuyerTargets(purchases), ct);
        return Preview(cartId, plan, includeCarrierWarnings: false);
    }

    public async Task<Result<PhysicalCancellationPreviewResponse>> PreviewForAdminAsync(
        Guid purchaseId, int quantity, CancellationToken ct)
    {
        var owner = await store.FindOwnerAsync(purchaseId, ct);
        if (owner is null)
        {
            return NotFound<PhysicalCancellationPreviewResponse>();
        }

        var cart = await store.FindCartAsync(owner.CartId, ct);
        var purchases = await store.GetPurchasesAsync(owner.CartId, ct);
        if (!IsVisiblePurchase(purchases, purchaseId))
            return NotFound<PhysicalCancellationPreviewResponse>();
        var plan = await PlanAsync(cart!, purchases, AdminTargets(purchases, purchaseId, quantity), ct);
        return Preview(owner.CartId, plan, includeCarrierWarnings: true);
    }

    public async Task<Result<PhysicalCancellationResponse>> CancelForBuyerAsync(
        Guid buyerId, Guid cartId, Guid operationId, string reason, CancellationToken ct)
    {
        var initialCart = VisibleCart(await carts.FindAsync(cartId, buyerId, ct));
        if (initialCart is null)
        {
            return NotFound<PhysicalCancellationResponse>();
        }

        var normalizedReason = reason.Trim();
        var stepResult = await store.ExecuteAsync(buyerId, cartId, async () =>
        {
            var existingPaid = await store.GetOperationAsync(operationId, ct);
            if (existingPaid.Count > 0)
            {
                var sameOperation = existingPaid.All(x =>
                    x.CartId == cartId &&
                    x.Actor == PhysicalCancellationActor.Buyer &&
                    x.PerformedByUserId == new UserId(buyerId) &&
                    string.Equals(x.Reason, normalizedReason, StringComparison.Ordinal));
                var replay = await ReplayAsync(existingPaid, sameOperation, ct);
                return replay.IsSuccess
                    ? Result<BuyerCancellationStep>.Success(new BuyerCancellationStep(replay.Value, false, false, string.Empty))
                    : Copy<BuyerCancellationStep>(replay);
            }

            var existingUnpaid = await store.GetReservationCancellationAsync(operationId, ct);
            if (existingUnpaid is not null)
            {
                var sameOperation =
                    existingUnpaid.CartId == cartId &&
                    existingUnpaid.BuyerId == new UserId(buyerId) &&
                    string.Equals(existingUnpaid.Reason, normalizedReason, StringComparison.Ordinal);
                if (!sameOperation)
                {
                    return ConflictResult<BuyerCancellationStep>();
                }

                var currentCart = await store.FindCartAsync(cartId, ct);
                var needsRelease = currentCart is not null &&
                    currentCart.Status != CartStatus.Paid &&
                    currentCart.ReservationId == existingUnpaid.ReservationId;
                return Result<BuyerCancellationStep>.Success(
                    new BuyerCancellationStep(ReservationReleasedResponse(operationId, cartId), needsRelease, false, string.Empty));
            }

            if (await store.IsOperationIdUsedElsewhereAsync(operationId, ct))
            {
                return ConflictResult<BuyerCancellationStep>();
            }

            var cart = VisibleCart(await store.FindCartAsync(cartId, ct));
            var invalid = CheckBuyerCart(cart);
            if (invalid is not null)
            {
                return Copy<BuyerCancellationStep>(invalid);
            }

            if (cart!.Status != CartStatus.Paid)
            {
                var reservationCancellation = PhysicalReservationCancellation.Create(
                    operationId, cart.Id, cart.ReservationId, new UserId(buyerId), normalizedReason);
                store.AddReservationCancellation(reservationCancellation);
                return Result<BuyerCancellationStep>.Success(
                    new BuyerCancellationStep(ReservationReleasedResponse(operationId, cartId), true, false, string.Empty));
            }

            var purchases = await store.GetPurchasesAsync(cartId, ct);
            var plan = await PlanAsync(cart, purchases, BuyerTargets(purchases), ct);
            var applied = await ApplyAsync(
                plan, buyerId, operationId, PhysicalCancellationActor.Buyer, new UserId(buyerId), normalizedReason, ct);
            return applied.IsSuccess
                ? Result<BuyerCancellationStep>.Success(new BuyerCancellationStep(applied.Value, false, true, cart.ScopeId))
                : Copy<BuyerCancellationStep>(applied);
        }, ct);

        if (stepResult.IsFailure)
        {
            return Copy<PhysicalCancellationResponse>(stepResult);
        }

        var step = stepResult.Value;
        if (step.NeedsReservationRelease)
        {
            // پرداخت ناتمام: ردیف عملیات پیش‌تر پایدار شده تا در شکست ۵۰۳ حفظ شود؛ اکنون آزادسازی اجرا می‌شود.
            var released = await cartService.CancelAsync(buyerId, cartId, ct);
            if (released.IsFailure)
            {
                return released.ErrorCode == CartErrorCodes.Unavailable
                    ? Result<PhysicalCancellationResponse>.Failure(
                        PhysicalCancellationErrors.Unavailable, PhysicalCancellationErrorCodes.Unavailable)
                    : ConflictResult<PhysicalCancellationResponse>();
            }

            if (released.Value.Status == nameof(CartStatus.Paid))
            {
                return ConflictResult<PhysicalCancellationResponse>();
            }

            return Result<PhysicalCancellationResponse>.Success(step.Response);
        }

        var finalResult = await RestockAfterCommitAsync(Result<PhysicalCancellationResponse>.Success(step.Response), ct);
        if (finalResult.IsSuccess && step.NewlyAppliedPaid && notificationPublisher is not null)
        {
            await notificationPublisher.NotifyPhysicalCancelledAsync(
                buyerId,
                step.ScopeId,
                cartId,
                operationId,
                byAdmin: false,
                normalizedReason,
                refundAmountNoor: finalResult.Value.TotalRefundInNoor,
                ct: ct);
        }

        return finalResult;
    }

    public async Task<Result<PhysicalCancellationResponse>> CancelForAdminAsync(
        Guid adminId, Guid purchaseId, int quantity, Guid operationId, string reason, CancellationToken ct)
    {
        var owner = await store.FindOwnerAsync(purchaseId, ct);
        if (owner is null)
        {
            return NotFound<PhysicalCancellationResponse>();
        }

        var normalizedReason = reason.Trim();
        var newlyApplied = false;
        var scopeId = string.Empty;
        var isPartial = false;
        string? itemTitle = null;
        var result = await store.ExecuteAsync(owner.BuyerId, owner.CartId, async () =>
        {
            var existing = await store.GetOperationAsync(operationId, ct);
            if (existing.Count > 0)
            {
                var sameOperation = existing.Count == 1 &&
                    existing[0].PurchaseId.Value == purchaseId &&
                    existing[0].Quantity == quantity &&
                    existing[0].Actor == PhysicalCancellationActor.Admin &&
                    existing[0].PerformedByUserId == new UserId(adminId) &&
                    string.Equals(existing[0].Reason, normalizedReason, StringComparison.Ordinal);
                return await ReplayAsync(existing, sameOperation, ct);
            }

            var existingUnpaid = await store.GetReservationCancellationAsync(operationId, ct);
            if (existingUnpaid is not null || await store.IsOperationIdUsedElsewhereAsync(operationId, ct))
            {
                return ConflictResult<PhysicalCancellationResponse>();
            }

            var cart = await store.FindCartAsync(owner.CartId, ct);
            var purchases = await store.GetPurchasesAsync(owner.CartId, ct);
            if (cart?.ScopeId != FinancialScope.TarheElahi || !IsVisiblePurchase(purchases, purchaseId))
                return NotFound<PhysicalCancellationResponse>();
            var plan = await PlanAsync(cart, purchases, AdminTargets(purchases, purchaseId, quantity), ct);
            var applied = await ApplyAsync(
                plan, owner.BuyerId, operationId, PhysicalCancellationActor.Admin, new UserId(adminId), normalizedReason, ct);
            if (applied.IsSuccess)
            {
                newlyApplied = true;
                scopeId = cart.ScopeId;
                isPartial = purchases.Any(p => p.RemainingQuantity > 0);
                itemTitle = purchases.FirstOrDefault(p => p.Id.Value == purchaseId)?.ProductTitle;
            }
            return applied;
        }, ct);

        var finalResult = await RestockAfterCommitAsync(result, ct);
        if (finalResult.IsSuccess && newlyApplied && notificationPublisher is not null)
        {
            await notificationPublisher.NotifyPhysicalCancelledAsync(
                owner.BuyerId,
                scopeId,
                owner.CartId,
                operationId,
                byAdmin: true,
                normalizedReason,
                isPartial: isPartial,
                itemTitle: itemTitle,
                cancelledQuantity: quantity,
                refundAmountNoor: finalResult.Value.TotalRefundInNoor,
                ct: ct);
        }

        return finalResult;
    }

    /// <summary>
    /// پس از commit برگشت نور، و در بازپخش همان عملیات، برگشت موجودی تأییدنشده دوباره امتحان می‌شود.
    /// نتیجهٔ استرپی پاسخ لغو را تغییر نمی‌دهد؛ شکست آن در صف تلاش مجدد می‌ماند.
    /// </summary>
    private async Task<Result<PhysicalCancellationResponse>> RestockAfterCommitAsync(
        Result<PhysicalCancellationResponse> result, CancellationToken ct)
    {
        if (result.IsSuccess)
        {
            await restock.RestockAsync(result.Value.OperationId, ct);
        }

        return result;
    }

    private static Cart? VisibleCart(Cart? cart) =>
        cart?.ScopeId == FinancialScope.TarheElahi ? cart : null;

    private static bool IsVisiblePurchase(IReadOnlyList<PhysicalProductPurchase> purchases, Guid purchaseId) =>
        purchases.Any(x => x.Id.Value == purchaseId && x.ScopeId == FinancialScope.TarheElahi);

    private static Result? CheckBuyerCart(Cart? cart)
    {
        if (cart is null)
        {
            return NotFound<PhysicalCancellationResponse>();
        }

        if (cart.Items.All(x => x.ItemType != ProductItemType.Product))
        {
            return Result.Conflict(PhysicalCancellationErrors.NoPhysicalItems, PhysicalCancellationErrorCodes.Conflict);
        }

        // نتیجهٔ نامعلوم بانکی به‌صورت حدسی آزاد نمی‌شود (I09-C).
        if (cart.Status == CartStatus.AwaitingTopUp)
        {
            return Result.Conflict(PhysicalCancellationErrors.AwaitingTopUp, PhysicalCancellationErrorCodes.Conflict);
        }

        return null;
    }

    private static IReadOnlyList<PhysicalCancellationTarget> BuyerTargets(
        IReadOnlyList<PhysicalProductPurchase> purchases) =>
        purchases
            .Where(x => x.RemainingQuantity > 0)
            .Select(x => new PhysicalCancellationTarget(x, x.RemainingQuantity))
            .ToArray();

    private static IReadOnlyList<PhysicalCancellationTarget> AdminTargets(
        IReadOnlyList<PhysicalProductPurchase> purchases, Guid purchaseId, int quantity) =>
        purchases
            .Where(x => x.Id.Value == purchaseId)
            .Select(x => new PhysicalCancellationTarget(x, quantity))
            .ToArray();

    private async Task<Result<PhysicalCancellationPlan>> PlanAsync(
        Cart cart,
        IReadOnlyList<PhysicalProductPurchase> purchases,
        IReadOnlyList<PhysicalCancellationTarget> targets,
        CancellationToken ct)
    {
        var shippingPaid = cart.ShippingAmountInNoor > 0
            ? await store.GetShippingPaymentAsync(cart.Id, ct)
            : new PaymentShares(0m, 0m);

        return PhysicalCancellationPlanner.Plan(cart, purchases, targets, shippingPaid);
    }

    private async Task<Result<PhysicalCancellationResponse>> ApplyAsync(
        Result<PhysicalCancellationPlan> planResult,
        Guid buyerId,
        Guid operationId,
        PhysicalCancellationActor actor,
        UserId performedBy,
        string reason,
        CancellationToken ct)
    {
        if (planResult.IsFailure)
        {
            return Copy<PhysicalCancellationResponse>(planResult);
        }

        var plan = planResult.Value;
        var buyer = new UserId(buyerId);
        var rows = new List<PhysicalProductCancellation>();

        for (var i = 0; i < plan.Lines.Count; i++)
        {
            var line = plan.Lines[i];
            var isLast = i == plan.Lines.Count - 1;
            var shippingRefund = isLast ? plan.ShippingRefund : new PaymentShares(0m, 0m);

            line.Purchase.RecordCancellation(line.Quantity, line.Refund);
            var row = PhysicalProductCancellation.Create(
                operationId, line.Purchase, line.Quantity, line.Refund, shippingRefund, actor, performedBy, reason);
            store.Add(row);
            rows.Add(row);

            await CreditAsync(buyer, line.Purchase.ScopeId, line.Refund, operationId, line.Purchase.Id.ToString(), performedBy, reason, ct);
        }

        await CreditAsync(
            buyer, plan.Lines[0].Purchase.ScopeId, plan.ShippingRefund, operationId, plan.Lines[0].Purchase.CartId.ToString(), performedBy, reason, ct);

        if (actor == PhysicalCancellationActor.Admin)
        {
            await store.RecordLastEditedByAdminAsync(
                plan.Lines[0].Purchase.CartId, performedBy.Value, DateTime.UtcNow, ct);
        }

        return Result<PhysicalCancellationResponse>.Success(
            Response(rows, plan.Lines.Select(x => x.Purchase).ToArray()));
    }

    private async Task CreditAsync(
        UserId buyer,
        string scopeId,
        PaymentShares refund,
        Guid operationId,
        string referenceId,
        UserId performedBy,
        string reason,
        CancellationToken ct)
    {
        // مرجع برگشت همان مرجع ثبت خرید است تا ثبت معکوس به تراکنش اصلی متصل بماند.
        if (refund.RegularInNoor > 0)
        {
            await noorCredit.CreditAsync(new NoorCreditRequest(
                scopeId, buyer, refund.RegularInNoor, LedgerBalanceType.Regular, LedgerReferenceType.Refund,
                referenceId, performedBy, reason, operationId), ct);
        }

        if (refund.GiftInNoor > 0)
        {
            await noorCredit.CreditAsync(new NoorCreditRequest(
                scopeId, buyer, refund.GiftInNoor, LedgerBalanceType.Gift, LedgerReferenceType.Refund,
                referenceId, performedBy, reason, operationId), ct);
        }
    }

    private async Task<Result<PhysicalCancellationResponse>> ReplayAsync(
        IReadOnlyList<PhysicalProductCancellation> existing, bool sameOperation, CancellationToken ct)
    {
        if (!sameOperation)
        {
            return ConflictResult<PhysicalCancellationResponse>();
        }

        var purchases = await store.GetPurchasesAsync(existing[0].CartId, ct);
        return Result<PhysicalCancellationResponse>.Success(Response(existing, purchases));
    }

    private static PhysicalCancellationResponse Response(
        IReadOnlyList<PhysicalProductCancellation> rows, IReadOnlyList<PhysicalProductPurchase> purchases)
    {
        var items = rows
            .Select(row =>
            {
                var purchase = purchases.Single(x => x.Id == row.PurchaseId);
                return new PhysicalCancellationItemResponse(
                    purchase.Id.Value, purchase.ExternalProductId, purchase.ProductTitle,
                    row.Quantity, row.RegularRefundInNoor, row.GiftRefundInNoor);
            })
            .ToArray();
        var shippingRegular = rows.Sum(x => x.ShippingRegularRefundInNoor);
        var shippingGift = rows.Sum(x => x.ShippingGiftRefundInNoor);
        var total = items.Sum(x => x.RegularRefundInNoor + x.GiftRefundInNoor) + shippingRegular + shippingGift;

        return new PhysicalCancellationResponse(
            rows[0].OperationId,
            rows[0].CartId,
            nameof(PhysicalCancellationOutcome.Refunded),
            rows[0].Actor.ToString(),
            items,
            shippingRegular,
            shippingGift,
            total,
            rows[0].CreatedAtUtc);
    }

    /// <summary>
    /// پیش‌نمایش لغو. هشدار مرسولهٔ پرداخت‌نشده فقط برای ادمین نمایش داده می‌شود؛
    /// خریدار نیازی به دانستن وضعیت داخلی واسط پستی ندارد و برگشت نور او تغییری نمی‌کند.
    /// </summary>
    private static Result<PhysicalCancellationPreviewResponse> Preview(
        Guid cartId, Result<PhysicalCancellationPlan> planResult, bool includeCarrierWarnings)
    {
        if (planResult.IsFailure)
        {
            return Copy<PhysicalCancellationPreviewResponse>(planResult);
        }

        var plan = planResult.Value;
        var items = plan.Lines
            .Select(x => new PhysicalCancellationItemResponse(
                x.Purchase.Id.Value, x.Purchase.ExternalProductId, x.Purchase.ProductTitle,
                x.Quantity, x.Refund.RegularInNoor, x.Refund.GiftInNoor))
            .ToArray();
        var total = plan.Lines.Sum(x => x.Refund.TotalInNoor) + plan.ShippingRefund.TotalInNoor;
        var warnings = plan.WarningCodes
            .Where(code => includeCarrierWarnings ||
                !string.Equals(code, PhysicalCancellationWarningCodes.CarrierPaymentPending, StringComparison.Ordinal))
            .Select(code => new PhysicalCancellationWarning(code, WarningMessage(code)))
            .ToArray();

        return Result<PhysicalCancellationPreviewResponse>.Success(new PhysicalCancellationPreviewResponse(
            cartId,
            nameof(PhysicalCancellationOutcome.Refunded),
            items,
            plan.ShippingRefund.RegularInNoor,
            plan.ShippingRefund.GiftInNoor,
            total,
            warnings));
    }

    private static string WarningMessage(string code) => code switch
    {
        PhysicalCancellationWarningCodes.CouponRemoved => PhysicalCancellationErrors.WarningCouponRemoved,
        PhysicalCancellationWarningCodes.FreeShippingRemoved => PhysicalCancellationErrors.WarningFreeShippingRemoved,
        PhysicalCancellationWarningCodes.CarrierPaymentPending => PhysicalCancellationErrors.WarningCarrierPaymentPending,
        _ => PhysicalCancellationErrors.WarningShippingNotRefunded
    };

    private static Result<T> NotFound<T>() =>
        Result<T>.NotFound(PhysicalCancellationErrors.NotFound, PhysicalCancellationErrorCodes.NotFound);

    private static Result<T> ConflictResult<T>() =>
        Result<T>.Conflict(PhysicalCancellationErrors.Conflict, PhysicalCancellationErrorCodes.Conflict);

    private static Result<T> Copy<T>(Result failure) => failure.Status switch
    {
        ResultStatus.NotFound => Result<T>.NotFound(failure.ErrorMessage, failure.ErrorCode),
        ResultStatus.Conflict => Result<T>.Conflict(failure.ErrorMessage!, failure.ErrorCode),
        _ => Result<T>.Failure(failure.ErrorMessage!, failure.ErrorCode)
    };

    private static PhysicalCancellationResponse ReservationReleasedResponse(Guid operationId, Guid cartId) =>
        new(operationId, cartId, nameof(PhysicalCancellationOutcome.ReservationReleased),
            nameof(PhysicalCancellationActor.Buyer), [], 0m, 0m, 0m, null);

    private sealed record BuyerCancellationStep(
        PhysicalCancellationResponse Response,
        bool NeedsReservationRelease,
        bool NewlyAppliedPaid,
        string ScopeId);
}
