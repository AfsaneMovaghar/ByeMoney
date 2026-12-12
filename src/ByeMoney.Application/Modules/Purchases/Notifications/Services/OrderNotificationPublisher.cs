using System.Globalization;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Modules.Purchases.Notifications.Interfaces;
using ByeMoney.Application.Modules.TarhElahiIntegration.DTOs;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using ByeMoney.Application.Resources;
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
            ? OrderNotifications.OrderShippedMessage
            : Format(OrderNotifications.OrderShippedWithTrackingMessage, trackingCode.Trim());

        return SendSafeAsync(
            buyerId, scopeId, "shipped",
            OrderNotifications.OrderShippedTitle,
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
            OrderNotifications.OrderDeliveredTitle,
            OrderNotifications.OrderDeliveredMessage,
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
            OrderNotifications.CarrierReturnedTitle,
            OrderNotifications.CarrierReturnedMessage,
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
            CarrierReturnResolution.DeliveryConfirmed => OrderNotifications.CarrierReturnResolvedDeliveredMessage,
            CarrierReturnResolution.ClosedWithoutSettlement => OrderNotifications.CarrierReturnResolvedClosedMessage,
            _ => OrderNotifications.CarrierReturnResolvedDefaultMessage
        };

        return SendSafeAsync(
            buyerId, scopeId, "order_status",
            OrderNotifications.CarrierReturnResolvedTitle,
            message,
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:carrier_return_resolved:{resolution}",
            ct);
    }

    public Task NotifyPhysicalCancelledAsync(
        Guid buyerId,
        string scopeId,
        Guid cartId,
        Guid operationId,
        bool byAdmin,
        string? reason,
        bool isPartial = false,
        string? itemTitle = null,
        int? cancelledQuantity = null,
        decimal? refundAmountNoor = null,
        CancellationToken ct = default)
    {
        var rawId = $"cart:{cartId:D}";
        var reasonPart = string.IsNullOrWhiteSpace(reason)
            ? string.Empty
            : Format(OrderNotifications.ReasonSuffix, reason.Trim());

        string title;
        string message;

        if (!byAdmin)
        {
            title = OrderNotifications.PhysicalCancelledByBuyerTitle;
            message = OrderNotifications.PhysicalCancelledByBuyerMessage;
        }
        else if (isPartial)
        {
            title = OrderNotifications.PhysicalPartiallyCancelledByAdminTitle;
            message = !string.IsNullOrWhiteSpace(itemTitle) && cancelledQuantity is > 0
                ? Format(OrderNotifications.PhysicalPartiallyCancelledByAdminWithItemMessage, cancelledQuantity.Value, itemTitle.Trim(), reasonPart)
                : Format(OrderNotifications.PhysicalPartiallyCancelledByAdminMessage, reasonPart);
        }
        else
        {
            title = OrderNotifications.PhysicalCancelledByAdminTitle;
            message = Format(OrderNotifications.PhysicalCancelledByAdminMessage, reasonPart);
        }

        var sms = refundAmountNoor is > 0
            ? new TarhElahiSmsDto { Kind = "refund", AmountNoor = refundAmountNoor.Value }
            : null;

        return SendSafeAsync(
            buyerId, scopeId, "canceled",
            title,
            message,
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:canceled:{operationId:D}",
            ct,
            sms);
    }

    public Task NotifyClosedParcelRefundedAsync(
        Guid buyerId,
        string scopeId,
        Guid cartId,
        Guid operationId,
        string? reason,
        decimal? refundAmountNoor = null,
        CancellationToken ct = default)
    {
        var rawId = $"cart:{cartId:D}";
        var reasonPart = string.IsNullOrWhiteSpace(reason)
            ? string.Empty
            : Format(OrderNotifications.ParenthesizedNoteSuffix, reason.Trim());
        var message = Format(OrderNotifications.ClosedParcelRefundedMessage, reasonPart);
        var sms = refundAmountNoor is > 0
            ? new TarhElahiSmsDto { Kind = "refund", AmountNoor = refundAmountNoor.Value }
            : null;

        return SendSafeAsync(
            buyerId, scopeId, "refunded",
            OrderNotifications.ClosedParcelRefundedTitle,
            message,
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:refunded:{operationId:D}",
            ct,
            sms);
    }

    public Task NotifyGiftNoorGrantedAsync(
        Guid userId,
        string scopeId,
        Guid batchId,
        decimal amountNoor,
        string? reason,
        string? externalUserId = null,
        CancellationToken ct = default)
    {
        var rawId = $"gift:{batchId:D}";
        var amountText = amountNoor % 1 == 0
            ? amountNoor.ToString("N0", CultureInfo.InvariantCulture)
            : amountNoor.ToString("0.##", CultureInfo.InvariantCulture);
        var reasonPart = string.IsNullOrWhiteSpace(reason)
            ? string.Empty
            : Format(OrderNotifications.ParenthesizedNoteSuffix, reason.Trim());
        var message = Format(OrderNotifications.GiftNoorGrantedMessage, amountText, reasonPart);
        var sms = amountNoor > 0
            ? new TarhElahiSmsDto { Kind = "gift", AmountNoor = amountNoor }
            : null;

        return SendSafeAsync(
            userId, scopeId, "confirmed",
            OrderNotifications.GiftNoorGrantedTitle,
            message,
            hint: null,
            "/profile/wallet",
            rawId,
            $"{rawId}:granted:{userId:D}",
            ct,
            sms,
            externalUserId);
    }

    public Task NotifyOrderPaymentRejectedAsync(
        Guid buyerId, string scopeId, Guid? cartId, Guid topUpId, string? reason, CancellationToken ct = default)
    {
        var rawId = OrderRawId(cartId, topUpId);
        var reasonPart = string.IsNullOrWhiteSpace(reason)
            ? string.Empty
            : Format(OrderNotifications.ReasonSuffix, reason.Trim());
        var message = Format(OrderNotifications.PaymentRejectedMessage, reasonPart);

        return SendSafeAsync(
            buyerId, scopeId, "rejected",
            OrderNotifications.PaymentRejectedTitle,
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
            ? OrderNotifications.PaymentReversedMessage
            : OrderNotifications.PaymentFailedMessage;
        var link = cartId.HasValue ? "/cart" : $"/profile/orders/{rawId}";

        return SendSafeAsync(
            buyerId, scopeId, "payment_failed",
            OrderNotifications.PaymentFailedTitle,
            message,
            hint: OrderNotifications.PaymentFailedHint,
            link,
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
            OrderNotifications.PaymentUnderReviewTitle,
            OrderNotifications.PaymentUnderReviewMessage,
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
            confirmed ? OrderNotifications.ReviewResolvedConfirmedTitle : OrderNotifications.ReviewResolvedOtherTitle,
            confirmed
                ? OrderNotifications.ReviewResolvedConfirmedMessage
                : OrderNotifications.ReviewResolvedOtherMessage,
            hint: null,
            $"/profile/orders/{rawId}",
            rawId,
            $"{rawId}:review_resolved:{caseId}:{outcomeCode}",
            ct);
    }

    private static string OrderRawId(Guid? cartId, Guid topUpId) =>
        cartId.HasValue ? $"cart:{cartId.Value:D}" : $"topup:{topUpId:D}";

    private static string Format(string template, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, template, args);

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
        CancellationToken ct,
        TarhElahiSmsDto? sms = null,
        string? externalUserId = null)
    {
        if (!string.Equals(scopeId, FinancialScope.TarheElahi, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var resolvedExternalUserId = !string.IsNullOrWhiteSpace(externalUserId)
                ? externalUserId.Trim()
                : (await userRepository.GetByIdAsync(new UserId(buyerId), ct))?.ExternalUserId;

            if (string.IsNullOrWhiteSpace(resolvedExternalUserId))
            {
                return;
            }

            await notificationClient.SendNotificationAsync(new TarhElahiUserNotificationDto
            {
                ExternalUserId = resolvedExternalUserId,
                Type = type,
                Title = title,
                Message = message,
                Hint = hint,
                Link = link,
                RawId = rawId,
                EventKey = eventKey,
                Sms = sms,
            }, ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Order notification canceled by caller for event {EventKey}.", eventKey);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Order notification failed for event {EventKey}.", eventKey);
        }
    }
}
