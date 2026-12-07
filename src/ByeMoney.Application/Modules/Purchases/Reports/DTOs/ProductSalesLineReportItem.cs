namespace ByeMoney.Application.Modules.Purchases.Reports.DTOs;

/// <summary>
/// ردیف خام فروش محصول فیزیکی برای اعتبارسنجی داده و خروجی گزارش سود.
/// فیلدهای با پیشوند <c>Cart*</c> در سطح کل سبد (<c>CartId</c>) هستند و نباید برای ردیف‌های یک سبد جمع زده شوند.
/// </summary>
public sealed record ProductSalesLineReportItem(
    Guid PurchaseId,
    Guid CartId,
    string ScopeId,
    DateTime PurchasedAtUtc,
    string ExternalProductId,
    string ProductTitle,
    int Quantity,
    int CancelledQuantity,
    decimal UnitPriceInNoor,
    decimal GrossTotalInNoor,
    decimal? ItemDiscountInNoor,
    decimal? CouponDiscountInNoor,
    decimal FinalPaidInNoor,
    decimal? RegularAmountInNoor,
    decimal? GiftAmountInNoor,
    decimal RefundedRegularInNoor,
    decimal RefundedGiftInNoor,
    decimal? UnitSupplyCostAmount,
    string? UnitSupplyCostCurrency,
    decimal? ReferenceRialPerNoor,
    decimal CartShippingChargedInNoor,
    decimal? CartPackagingAmountInNoor,
    decimal? CartEstimatedCarrierCostIrr,
    decimal? CartActualCarrierCostIrr,
    string? CartActualCarrierCostCurrency,
    string FinancialStatus,
    string DeliveryStatus);
