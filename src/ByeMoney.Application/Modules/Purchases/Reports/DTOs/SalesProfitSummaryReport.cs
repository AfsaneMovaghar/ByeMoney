namespace ByeMoney.Application.Modules.Purchases.Reports.DTOs;

/// <summary>
/// جمع بازه. مبلغ کارت‌ها فقط سفارش‌های کامل است و اگر هیچ سفارش کاملی نباشد <c>null</c> می‌ماند، نه صفر.
/// سفارش ناقص در <see cref="SalesProfitSummaryReport.IncompleteOrderCount"/> و فروشش در
/// <see cref="SalesProfitSummaryReport.ExcludedOrdersNetSalesInNoor"/> دیده می‌شود و بی‌صدا صفر نمی‌شود.
/// <see cref="SalesProfitSummaryReport.ItemsProfitInNoor"/> سود ناخالص کالاست: نور عادی باقی‌مانده منهای بهای خرید.
/// نور هدیه، ارسال و بسته‌بندی داخل آن نیستند.
/// <see cref="SalesProfitSummaryReport.ItemsProfitBeforeGiftInIrr"/> همان سود ریالیِ پیش از کسر هدیه است.
/// </summary>
public sealed record SalesProfitSummaryReport(
    DateTime FromUtc,
    DateTime ToUtc,
    string ScopeId,
    int OrderCount,
    int CompleteOrderCount,
    int IncompleteOrderCount,
    decimal ExcludedOrdersNetSalesInNoor,
    decimal? NetItemsSalesInNoor,
    decimal? NetItemsSalesInIrr,
    decimal? TotalCogsInIrr,
    decimal? ItemsProfitBeforeGiftInIrr,
    decimal? ContributionAfterGiftInIrr,
    decimal? TotalItemDiscountInNoor,
    decimal? TotalCouponDiscountInNoor,
    decimal? NetGiftConsumedInNoor,
    decimal? NetGiftConsumedInIrr,
    decimal NetShippingRevenueInNoor,
    decimal PackagingReceivedInNoor,
    int PackagingUnrecordedOrderCount,
    decimal? ItemsProfitInNoor,
    IReadOnlyList<SalesProfitProductSummaryItem> Products);

/// <summary>
/// جمع یک کالا. <see cref="SalesProfitProductSummaryItem.ProfitInNoor"/> سود ناخالص همان قلم‌هایی است که
/// قیمت خرید، نرخ و سهم هدیه دارند. <see cref="SalesProfitProductSummaryItem.ProfitBeforeGiftInIrr"/> پیش از کسر هدیه است.
/// تعداد و فروش نوری همهٔ ردیف‌ها را شامل می‌شود.
/// </summary>
public sealed record SalesProfitProductSummaryItem(
    string ExternalProductId,
    string ProductTitle,
    int NetQuantity,
    int LineCount,
    int CompleteLineCount,
    int IncompleteLineCount,
    decimal NetSalesInNoor,
    decimal? NetSalesInIrr,
    decimal? CogsInIrr,
    decimal? ProfitBeforeGiftInIrr,
    decimal? NetItemDiscountInNoor,
    decimal? ProfitInNoor,
    IReadOnlyList<decimal> ReferenceRialPerNoorRates,
    string? ExternalParentId = null);
