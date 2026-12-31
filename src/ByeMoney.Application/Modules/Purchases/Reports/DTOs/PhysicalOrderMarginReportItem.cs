namespace ByeMoney.Application.Modules.Purchases.Reports.DTOs;

/// <summary>
/// یک ردیف به‌ازای هر سبد دارای کالای فیزیکی. سهم پس از هدیه سود خالص سفارش نیست.
/// ارسال، بسته‌بندی و هزینهٔ واقعی حمل فقط اطلاعاتی‌اند و در هیچ فرمول سود یا سهمی ضرب یا جمع نمی‌شوند.
/// <c>ActualCarrierCostIrr</c> تا نمونهٔ قطعی پاسخ پستکس null می‌ماند.
/// </summary>
public sealed record PhysicalOrderMarginReportItem(
    Guid CartId,
    string ScopeId,
    DateTime PurchasedAtUtc,
    int ItemCount,
    int TotalNetQuantity,
    decimal NetItemsSalesInNoor,
    decimal? NetItemsSalesInIrr,
    decimal? TotalDiscountInNoor,
    decimal? NetItemDiscountInNoor,
    decimal? NetCouponDiscountInNoor,
    string? CouponCode,
    decimal? NetGiftConsumedInNoor,
    decimal? NetGiftConsumedInIrr,
    decimal? TotalCogsInIrr,
    decimal? ItemsProfitBeforeIncentivesInIrr,
    decimal? OrderContributionAfterGiftInIrr,
    decimal NetShippingRevenueInNoor,
    decimal? PackagingAmountInNoor,
    decimal? ActualCarrierCostIrr,
    bool HasPhysicalShipmentWithZeroShippingRevenue,
    bool IsAdminFreeOrder,
    string ProfitCompletenessStatus,
    IReadOnlyList<string> MissingComponents,
    decimal? ItemsProfitInNoor,
    IReadOnlyList<decimal> ReferenceRialPerNoorRates, decimal? CancelledPostexCostIrr = null, bool? CancelledPostexRefundConfirmed = null);

/// <summary>
/// شمار سفارش‌های فیزیکی فیلترشده که مبلغ ارسالِ ثبت‌شده روی سبد صفر است.
/// برگشت بعدی کرایه این شمار را عوض نمی‌کند و سفارش فقط-دیجیتال هرگز داخل آن نیست.
/// </summary>
public sealed record PhysicalOrderMarginsSummary(int PhysicalOrdersWithZeroShippingRevenueCount);

public sealed record PhysicalOrderMarginsReport(
    IReadOnlyList<PhysicalOrderMarginReportItem> Items,
    int Page,
    int PageSize,
    int TotalCount,
    PhysicalOrderMarginsSummary Summary);
