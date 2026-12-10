using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Modules.Purchases.Notifications.Interfaces;
using ByeMoney.Application.Modules.TarhElahiIntegration.DTOs;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using ByeMoney.Application.Modules.Wallet.Constants;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using Microsoft.Extensions.Logging;

namespace ByeMoney.Application.Modules.Purchases.Notifications.Services;

public sealed class OrderNotificationPublisher(
    IUserRepository userRepository,
    ITarhElahiNotificationClient notificationClient,
    ILogger<OrderNotificationPublisher> logger) : IOrderNotificationPublisher
{
    public Task NotifyOrderShippedAsync(
        Guid buyerId, string scopeId, Guid cartId, string? trackingCode, CancellationToken ct = default)
    {
        var rawId = $"cart:{cartId:D}";
        var codePart = string.IsNullOrWhiteSpace(trackingCode) ? "dispatched" : trackingCode.Trim();
        var message = string.IsNullOrWhiteSpace(trackingCode)
            ? "مرسولهٔ سفارش شما تحویل پست شد و در مسیر ارسال است."
            : $"مرسولهٔ سفارش شما ارسال شد. کد رهگیری پستی: {trackingCode.Trim()}";

        return SendSafeAsync(
            buyerId, scopeId, "shipped",
            "سفارش شما ارسال شد 📦",
            message,
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:shipped:{codePart}",
            ct);
    }

    public Task NotifyOrderDeliveredAsync(
        Guid buyerId, string scopeId, Guid cartId, CancellationToken ct = default)
    {
        var rawId = $"cart:{cartId:D}";
        return SendSafeAsync(
            buyerId, scopeId, "delivered",
            "سفارش شما تحویل داده شد ✅",
            "مرسولهٔ سفارش شما با موفقیت تحویل داده شد.",
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:delivered",
            ct);
    }

    public Task NotifyCarrierReturnedAsync(
        Guid buyerId, string scopeId, Guid cartId, CancellationToken ct = default)
    {
        var rawId = $"cart:{cartId:D}";
        return SendSafeAsync(
            buyerId, scopeId, "order_status",
            "مرسولهٔ شما برگشت خورده است ⚠️",
            "مرسولهٔ سفارش شما از سوی پست برگشت خورده است. تیم پشتیبانی جهت پیگیری با شما هماهنگ خواهد کرد.",
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:carrier_returned",
            ct);
    }

    public Task NotifyCarrierReturnResolvedAsync(
        Guid buyerId, string scopeId, Guid cartId, CarrierReturnResolution resolution, CancellationToken ct = default)
    {
        var rawId = $"cart:{cartId:D}";
        var message = resolution switch
        {
            CarrierReturnResolution.DeliveryConfirmed => "وضعیت مرسولهٔ برگشتی بررسی و تحویل آن تایید شد.",
            CarrierReturnResolution.ClosedWithoutSettlement => "بررسی مرسولهٔ برگشتی نهایی شد. جزئیات را در صفحهٔ سفارش مشاهده کنید.",
            _ => "وضعیت مرسولهٔ برگشتی به‌روزرسانی شد."
        };

        return SendSafeAsync(
            buyerId, scopeId, "order_status",
            "وضعیت مرسولهٔ برگشتی به‌روزرسانی شد",
            message,
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:carrier_return_resolved:{resolution}",
            ct);
    }

    public Task NotifyPhysicalCancelledAsync(
        Guid buyerId, string scopeId, Guid cartId, Guid operationId, bool byAdmin, string? reason, CancellationToken ct = default)
    {
        var rawId = $"cart:{cartId:D}";
        var title = byAdmin ? "سفارش فیزیکی شما لغو شد ❌" : "لغو سفارش شما ثبت شد";
        var reasonPart = byAdmin && !string.IsNullOrWhiteSpace(reason) ? $" (علت: {reason.Trim()})" : string.Empty;
        var message = byAdmin
            ? $"سفارش فیزیکی شما توسط پشتیبانی لغو شد{reasonPart} و بازگشت وجه آن ثبت گردید."
            : "درخواست لغو سفارش فیزیکی شما با موفقیت ثبت شد و بازگشت وجه آن انجام گردید.";

        return SendSafeAsync(
            buyerId, scopeId, "canceled",
            title,
            message,
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:canceled:{operationId:D}",
            ct);
    }

    public Task NotifyClosedParcelRefundedAsync(
        Guid buyerId, string scopeId, Guid cartId, Guid operationId, string? reason, CancellationToken ct = default)
    {
        var rawId = $"cart:{cartId:D}";
        var reasonPart = !string.IsNullOrWhiteSpace(reason) ? $" ({reason.Trim()})" : string.Empty;
        var message = $"بازگشت وجه مربوط به مرسولهٔ بسته‌شدهٔ سفارش شما انجام شد{reasonPart}.";

        return SendSafeAsync(
            buyerId, scopeId, "refunded",
            "بازگشت وجه سفارش انجام شد 💳",
            message,
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:refunded:{operationId:D}",
            ct);
    }

    public Task NotifyOrderPaymentRejectedAsync(
        Guid buyerId, string scopeId, Guid? cartId, Guid topUpId, string? reason, CancellationToken ct = default)
    {
        var rawId = OrderRawId(cartId, topUpId);
        var reasonPart = !string.IsNullOrWhiteSpace(reason) ? $" (علت: {reason.Trim()})" : string.Empty;
        var message = $"پرداخت سفارش شما تایید نشد{reasonPart}.";

        return SendSafeAsync(
            buyerId, scopeId, "rejected",
            "پرداخت سفارش تایید نشد ❌",
            message,
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:rejected:{topUpId:D}",
            ct);
    }

    public Task NotifyOrderPaymentFailedAsync(
        Guid buyerId, string scopeId, Guid? cartId, Guid topUpId, bool reversed, CancellationToken ct = default)
    {
        var rawId = OrderRawId(cartId, topUpId);
        var message = reversed
            ? "تراکنش بانکی سفارش برگشت خورد و خرید تکمیل نشد. اقلام در سبد خرید شما محفوظ است."
            : "پرداخت آنلاین سفارش تکمیل نشد. اقلام در سبد خرید شما محفوظ است.";

        return SendSafeAsync(
            buyerId, scopeId, "payment_failed",
            "پرداخت آنلاین ناموفق بود ⚠️",
            message,
            hint: "اگر مبلغ از حسابتان کسر شده ولی دسترسی فعال نشده، ظرف حداکثر ۷۲ ساعت توسط بانک عودت می‌گردد، یا با پشتیبانی تماس بگیرید.",
            "/cart",
            rawId,
            $"{rawId}:payment_failed:{topUpId:D}",
            ct);
    }

    public Task NotifyOrderPaymentUnderReviewAsync(
        Guid buyerId, string scopeId, Guid? cartId, Guid topUpId, string caseId, CancellationToken ct = default)
    {
        var rawId = OrderRawId(cartId, topUpId);
        return SendSafeAsync(
            buyerId, scopeId, "pending_verification",
            "پرداخت در حال بررسی است ⏳",
            "تراکنش سفارش شما در حال استعلام و بررسی است. به محض تایید نهایی به شما اطلاع داده می‌شود.",
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:pending_verification:{caseId}",
            ct);
    }

    public Task NotifyOrderReviewResolvedAsync(
        Guid buyerId, string scopeId, Guid? cartId, Guid topUpId, string caseId, string outcomeCode, CancellationToken ct = default)
    {
        var rawId = OrderRawId(cartId, topUpId);
        var confirmed = string.Equals(outcomeCode, FinancialReviewOutcomeCodes.ConfirmedExceptional, StringComparison.Ordinal);

        return SendSafeAsync(
            buyerId, scopeId,
            confirmed ? "confirmed" : "rejected",
            confirmed ? "پرداخت سفارش تایید شد 🎉" : "نتیجهٔ بررسی پرداخت سفارش",
            confirmed
                ? "بررسی تراکنش سفارش شما با موفقیت تایید شد."
                : "بررسی تراکنش سفارش شما نهایی شد. جزئیات را در صفحهٔ سفارش مشاهده کنید.",
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:review_resolved:{caseId}:{outcomeCode}",
            ct);
    }

    private static string OrderRawId(Guid? cartId, Guid topUpId) =>
        cartId.HasValue ? $"cart:{cartId.Value:D}" : $"topup:{topUpId:D}";

    private async Task SendSafeAsync(
        Guid buyerId,
        string scopeId,
        string type,
        string title,
        string message,
        string? hint,
        string link,
        string rawId,
        string eventKey,
        CancellationToken ct)
    {
        if (!string.Equals(scopeId, FinancialScope.TarheElahi, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var user = await userRepository.GetByIdAsync(new UserId(buyerId), ct);
            if (string.IsNullOrWhiteSpace(user?.ExternalUserId))
            {
                return;
            }

            await notificationClient.SendNotificationAsync(new TarhElahiUserNotificationDto
            {
                ExternalUserId = user.ExternalUserId,
                Type = type,
                Title = title,
                Message = message,
                Hint = hint,
                Link = link,
                RawId = rawId,
                EventKey = eventKey,
            }, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Order notification failed for event {EventKey}.", eventKey);
        }
    }
}
