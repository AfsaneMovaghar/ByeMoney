namespace ByeMoney.Application.Modules.Purchases.Orders.DTOs;

/// <summary>
/// جزئیات سفارش برای ادمین. ادمین ثبت‌کننده و علت رایگانِ سفارش دستی فقط همین‌جا می‌آیند، نه در مسیر خریدار.
/// </summary>
public sealed record AdminOrderDetails(
    string BuyerExternalUserId,
    string? BuyerDisplayName,
    OrderDetails Order,
    OrderShippingAddress? ShippingAddress = null,
    string? CreatedByAdminExternalUserId = null,
    string? AdminFreeReason = null,
    ShippingOriginView? ShippingOrigin = null,
    decimal? ActualCarrierCostIrr = null,
    IReadOnlyList<AdminOrderGatewayTopUp>? GatewayTopUps = null,
    AdminOrderPaymentBreakdown? PaymentBreakdown = null,
    ByeMoney.Domain.Modules.Purchases.CancelledPostexShipment? CancelledPostexShipment = null,
    string? LastEditedByAdminExternalUserId = null,
    AdminShipmentParcelSuggestion? ShipmentParcelSuggestion = null,
    AdminShipmentParcelSelection? ShipmentParcelSelection = null);

public sealed record AdminShipmentParcelSelection(
    string ItemsVersion, int RecommendedBoxTypeId, int RecommendedWeightGrams,
    int BoxTypeId, int TotalWeightGrams, string Provider, string State);

public sealed record AdminShipmentParcelSuggestion(
    int BoxTypeId, int TotalWeightGrams, int LengthCm, int WidthCm, int HeightCm, string ItemsVersion);
