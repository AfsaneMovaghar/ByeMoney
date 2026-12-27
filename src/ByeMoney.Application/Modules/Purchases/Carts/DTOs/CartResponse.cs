using ByeMoney.Application.Modules.Purchases.Orders.DTOs;

namespace ByeMoney.Application.Modules.Purchases.Carts.DTOs;

public sealed record CartResponse(
    Guid CartId,
    string Status,
    string? CouponCode,
    decimal OriginalTotalInNoor,
    decimal ItemDiscountInNoor,
    decimal CouponDiscountInNoor,
    decimal PriceInNoor,
    decimal BalanceInNoor,
    decimal ShortfallInNoor,
    decimal AmountRial,
    DateTime ExpiresAtUtc,
    Guid? TopUpRequestId,
    string? TopUpStatus,
    IReadOnlyList<CartItemResponse> Items,
    decimal ShippingAmountInNoor = 0m,
    string? ShippingRuleLabel = null,
    bool IsUnderReview = false,
    string? ReviewCaseId = null,
    string? ReviewReasonCode = null,
    string? GatewayResultKind = null,
    ShippingOriginView? ShippingOrigin = null,
    MyOrderShippingAddress? ShippingAddress = null,
    string? AddressVersion = null,
    Guid ReservationId = default);

