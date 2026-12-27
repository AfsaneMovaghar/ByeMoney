namespace ByeMoney.Application.Modules.Purchases.Orders.DTOs;

public sealed record OrderListItem(
    string OrderId, string SourceType, Guid? CartId, DateTime CreatedAtUtc, DateTime UpdatedAtUtc,
    string FinancialStatus, string DeliveryStatus, decimal? FinalAmountInNoor, int ItemCount,
    string CarrierReturnStatus, decimal? ReferenceRialPerNoorAtPurchaseTime = null, OrderCheckoutBatch? SharedCheckout = null, string? ShippingOriginLabel = null);
