using System.Resources;

namespace ByeMoney.Application.Resources;

public static class OrderNotifications
{
    private static readonly ResourceManager Resources = new(
        "ByeMoney.Application.Resources.OrderNotifications", typeof(OrderNotifications).Assembly);

    public static string OrderShippedTitle => Get(nameof(OrderShippedTitle));
    public static string OrderShippedMessage => Get(nameof(OrderShippedMessage));
    public static string OrderShippedWithTrackingMessage => Get(nameof(OrderShippedWithTrackingMessage));
    public static string OrderDeliveredTitle => Get(nameof(OrderDeliveredTitle));
    public static string OrderDeliveredMessage => Get(nameof(OrderDeliveredMessage));
    public static string CarrierReturnedTitle => Get(nameof(CarrierReturnedTitle));
    public static string CarrierReturnedMessage => Get(nameof(CarrierReturnedMessage));
    public static string CarrierReturnResolvedTitle => Get(nameof(CarrierReturnResolvedTitle));
    public static string CarrierReturnResolvedDeliveredMessage => Get(nameof(CarrierReturnResolvedDeliveredMessage));
    public static string CarrierReturnResolvedClosedMessage => Get(nameof(CarrierReturnResolvedClosedMessage));
    public static string CarrierReturnResolvedDefaultMessage => Get(nameof(CarrierReturnResolvedDefaultMessage));
    public static string PhysicalCancelledByAdminTitle => Get(nameof(PhysicalCancelledByAdminTitle));
    public static string PhysicalPartiallyCancelledByAdminTitle => Get(nameof(PhysicalPartiallyCancelledByAdminTitle));
    public static string PhysicalCancelledByBuyerTitle => Get(nameof(PhysicalCancelledByBuyerTitle));
    public static string PhysicalCancelledByAdminMessage => Get(nameof(PhysicalCancelledByAdminMessage));
    public static string PhysicalPartiallyCancelledByAdminWithItemMessage => Get(nameof(PhysicalPartiallyCancelledByAdminWithItemMessage));
    public static string PhysicalPartiallyCancelledByAdminMessage => Get(nameof(PhysicalPartiallyCancelledByAdminMessage));
    public static string PhysicalCancelledByBuyerMessage => Get(nameof(PhysicalCancelledByBuyerMessage));
    public static string ReasonSuffix => Get(nameof(ReasonSuffix));
    public static string ClosedParcelRefundedTitle => Get(nameof(ClosedParcelRefundedTitle));
    public static string ClosedParcelRefundedMessage => Get(nameof(ClosedParcelRefundedMessage));
    public static string ParenthesizedNoteSuffix => Get(nameof(ParenthesizedNoteSuffix));
    public static string PaymentRejectedTitle => Get(nameof(PaymentRejectedTitle));
    public static string PaymentRejectedMessage => Get(nameof(PaymentRejectedMessage));
    public static string PaymentFailedTitle => Get(nameof(PaymentFailedTitle));
    public static string PaymentFailedMessage => Get(nameof(PaymentFailedMessage));
    public static string PaymentReversedMessage => Get(nameof(PaymentReversedMessage));
    public static string PaymentFailedHint => Get(nameof(PaymentFailedHint));
    public static string PaymentUnderReviewTitle => Get(nameof(PaymentUnderReviewTitle));
    public static string PaymentUnderReviewMessage => Get(nameof(PaymentUnderReviewMessage));
    public static string ReviewResolvedConfirmedTitle => Get(nameof(ReviewResolvedConfirmedTitle));
    public static string ReviewResolvedConfirmedMessage => Get(nameof(ReviewResolvedConfirmedMessage));
    public static string ReviewResolvedOtherTitle => Get(nameof(ReviewResolvedOtherTitle));
    public static string ReviewResolvedOtherMessage => Get(nameof(ReviewResolvedOtherMessage));
    public static string GiftNoorGrantedTitle => Get(nameof(GiftNoorGrantedTitle));
    public static string GiftNoorGrantedMessage => Get(nameof(GiftNoorGrantedMessage));

    private static string Get(string name) => Resources.GetString(name) ?? name;
}
