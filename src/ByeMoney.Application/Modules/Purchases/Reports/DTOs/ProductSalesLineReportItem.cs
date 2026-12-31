namespace ByeMoney.Application.Modules.Purchases.Reports.DTOs;

/// <summary>
/// ردیف فروش محصول فیزیکی. سود این ردیف فقط سود خود کالاست، نه سود خالص سفارش و نه سود پس از هزینه واقعی حمل.
/// <see cref="ProductProfitInIrr"/> فقط وقتی هر دو ورودی‌اش مقدار دارند پر می‌شود؛ null هرگز صفر فرض نمی‌شود.
/// تخفیف از مبلغ پرداخت‌شده دوباره کسر نمی‌شود. سهم پس از هدیه همان سود کالا منهای نور هدیهٔ مصرف‌شده است، نه سود حسابداری.
/// فیلدهای با پیشوند <c>Cart*</c> در سطح کل سبد تکرار شده‌اند، به قلم تخصیص داده نمی‌شوند و نباید بین ردیف‌ها جمع زده شوند.
/// <c>CartPackagingAmountInNoor</c> مبلغ دریافت‌شده از مشتری است، نه هزینه واقعی بسته‌بندی.
/// <c>CartActualCarrierCostIrr</c> تا نمونه قطعی پاسخ پستکس null می‌ماند.
/// <see cref="ProfitCalculationStatus"/> هنوز فقط هزینهٔ تأمین و نرخ مرجع را می‌سنجد.
/// <see cref="ProfitCompletenessStatus"/> علاوه بر آن تخصیص نور هدیه را هم لازم دارد.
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
    string DeliveryStatus,
    int NetQuantity,
    decimal NetSalesInNoor,
    decimal? CogsInIrr,
    decimal? NetSalesInIrr,
    decimal? ProductProfitInIrr,
    string ProfitCalculationStatus,
    decimal CartRefundedShippingAmountInNoor,
    decimal CartNetShippingRevenueInNoor,
    decimal? TotalDiscountInNoor,
    decimal? NetGiftConsumedInNoor,
    decimal? NetGiftConsumedInIrr,
    decimal? ItemContributionAfterGiftInIrr,
    string ProfitCompletenessStatus,
    IReadOnlyList<string> MissingComponents,
    decimal? NetItemDiscountInNoor,
    decimal? ProductProfitInNoor,
    string? ExternalParentId = null, decimal? CartCancelledPostexCostIrr = null, bool? CartCancelledPostexRefundConfirmed = null);
