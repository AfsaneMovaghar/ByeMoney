using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.Notifications.Interfaces;

public interface IOrderNotificationPublisher
{
    Task NotifyOrderShippedAsync(Guid buyerId, string scopeId, Guid cartId, string? trackingCode, CancellationToken ct = default);
    Task NotifyOrderDeliveredAsync(Guid buyerId, string scopeId, Guid cartId, CancellationToken ct = default);
    Task NotifyCarrierReturnedAsync(Guid buyerId, string scopeId, Guid cartId, CancellationToken ct = default);
    Task NotifyCarrierReturnResolvedAsync(Guid buyerId, string scopeId, Guid cartId, CarrierReturnResolution resolution, CancellationToken ct = default);
    Task NotifyPhysicalCancelledAsync(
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
        CancellationToken ct = default);
    Task NotifyClosedParcelRefundedAsync(
        Guid buyerId,
        string scopeId,
        Guid cartId,
        Guid operationId,
        string? reason,
        decimal? refundAmountNoor = null,
        CancellationToken ct = default);
    Task NotifyGiftNoorGrantedAsync(
        Guid userId,
        string scopeId,
        Guid batchId,
        decimal amountNoor,
        string? reason,
        string? externalUserId = null,
        CancellationToken ct = default);
    Task NotifyOrderPaymentRejectedAsync(Guid buyerId, string scopeId, Guid? cartId, Guid topUpId, string? reason, CancellationToken ct = default);
    Task NotifyOrderPaymentFailedAsync(Guid buyerId, string scopeId, Guid? cartId, Guid topUpId, bool reversed, CancellationToken ct = default);
    Task NotifyOrderPaymentUnderReviewAsync(Guid buyerId, string scopeId, Guid? cartId, Guid topUpId, string caseId, CancellationToken ct = default);
    Task NotifyOrderReviewResolvedAsync(Guid buyerId, string scopeId, Guid? cartId, Guid topUpId, string caseId, string outcomeCode, CancellationToken ct = default);
}
